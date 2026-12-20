using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Npgsql;
using PMSystem2.Api.Auth;
using PMSystem2.Api.Data;
using PMSystem2.Api.Hubs;
using PMSystem2.Api.Services;

// Enable Npgsql legacy timestamp behavior to allow DateTime with Kind=Unspecified
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);

// The API is launched interactively/by dotnet watch. Do not register the
// Windows Event Log provider because standard user accounts may not have write
// access to the .NET Runtime source, which can otherwise abort host startup.
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

// Optional machine-local settings. This file is ignored by Git so database
// credentials do not need to be committed to source control.
builder.Configuration.AddJsonFile(
    "appsettings.Local.json",
    optional: true,
    reloadOnChange: true);

// Two ports: machine API (Ports:MachinePort, default 5000) for Backup_Log2 / LineMonitor without login,
// web API (Ports:WebPort, default 5100) for browsers with login. Ports:Mode log|enforce, see docs/deploy-auth.md.
var portOptions = builder.Configuration.GetSection("Ports").Get<PortOptions>() ?? new PortOptions();
builder.WebHost.ConfigureKestrel(o => AuthStartup.ConfigurePorts(o, portOptions));

// Add Services to Container
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddMemoryCache();

// Configure SignalR
builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = true;
});

// Configure PostgreSQL DbContext
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") 
    ?? "Host=localhost;Port=5432;Database=pmsystem2;Username=postgres;Password=CHANGE_ME;Application Name=FCT-System-API;Maximum Pool Size=20;Minimum Pool Size=0;Connection Idle Lifetime=15;Connection Pruning Interval=5;Timeout=10;Command Timeout=60;";
var connectionBuilder = new NpgsqlConnectionStringBuilder(connectionString)
{
    ApplicationName = "FCT-System-API",
    MaxPoolSize = 50,
    MinPoolSize = 0,
    ConnectionIdleLifetime = 15,
    ConnectionPruningInterval = 5,
    Timeout = 10,
    CommandTimeout = 60
};

if (string.IsNullOrWhiteSpace(connectionBuilder.Password) ||
    connectionBuilder.Password.Equals("CHANGE_ME", StringComparison.Ordinal))
{
    throw new InvalidOperationException(
        "Database password is not configured. Create backend/appsettings.Local.json " +
        "from appsettings.Local.example.json or set ConnectionStrings__DefaultConnection.");
}

connectionString = connectionBuilder.ConnectionString;

// Server command: PMSystem2.Api.exe create-admin [--username X] [--full-name "Y"] [--password-stdin]
if (args.Length > 0 && args[0] == "create-admin")
{
    return await AdminCli.RunAsync(args, builder.Configuration);
}

// Login, accounts, permissions, CORS (origins from Auth:AllowedOrigins).
builder.AddPms2Auth(connectionString);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString, npgsqlOptions =>
        npgsqlOptions.EnableRetryOnFailure(
            maxRetryCount: 3,
            maxRetryDelay: TimeSpan.FromSeconds(1),
            errorCodesToAdd: new[] { PostgresErrorCodes.DeadlockDetected })));

// Register Application Services
builder.Services.AddSingleton<IMasterDataService, MasterDataService>();
builder.Services.AddScoped<IPcbService, PcbService>();
builder.Services.AddScoped<IInvalidPcbResultService, InvalidPcbResultService>();
builder.Services.AddScoped<IPinMaintenanceService, PinMaintenanceService>();
builder.Services.AddScoped<QualityReportDataService>();
 builder.Services.AddScoped<TxPowerAnalysisService>();
builder.Services.AddSingleton<ReportGenerationService>();
builder.Services.AddSingleton<MachineStatusService>();
builder.Services.AddHostedService<CpkOverviewIndexBootstrapService>();
builder.Services.AddHostedService<CpkCacheRefreshService>();

// Incremental CPK: request threads enqueue, one background loop computes,
// persists to cpk_current in batches and pushes changes over SignalR.
// (Replaces the per-PCB catalog INSERTs and the startup catalog rebuild.)
builder.Services.Configure<PMSystem2.Api.Services.Cpk.CpkOptions>(builder.Configuration.GetSection("Cpk"));
builder.Services.AddSingleton<PMSystem2.Api.Services.Cpk.CpkEngine>();
builder.Services.AddHostedService<PMSystem2.Api.Services.Cpk.CpkEngineService>();

// NTF/RTY quality summaries: uploads enqueue PIDs, one background worker refreshes them.
builder.Services.AddSingleton<QualitySummaryQueue>();
builder.Services.AddHostedService<QualitySummaryService>();

var app = builder.Build();

// Configure HTTP pipeline. CORS, routing, cookie and the access check run first so that
// swagger and static files are covered by the port / login rules too.
app.UsePms2Auth();

if (app.Environment.IsDevelopment() || true)
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseStaticFiles();
// wwwroot may not exist on the first startup. Register the upload directory
// explicitly so files created after startup are immediately available and
// previously uploaded improvement images do not return HTTP 404.
var uploadsRoot = Path.Combine(app.Environment.ContentRootPath, "wwwroot", "uploads");
Directory.CreateDirectory(uploadsRoot);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(uploadsRoot),
    RequestPath = "/uploads"
});
app.UseAuthorization();

app.MapControllers();
// Production hub: LineMonitor on the machine port, logged-in users on the web port.
app.MapHub<ProductionHub>("/hubs/production").WithMetadata(new MachineApiAttribute(), new RequireLoginAttribute());
// Command hub: Backup_Log2 PCs on the machine port only (admin on the web port).
app.MapHub<CommandHub>("/hubs/command").WithMetadata(new MachineApiAttribute());

// Initialize Database & Refresh Master Data Cache on Startup
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();

        // Persistent PID-level quality state used by NTF and system-wide RTY.
        // historical data is populated by scripts/backfill_quality_summaries.sql once per database.
        // Every ALTER / CREATE INDEX runs only when the column or index is missing: ALTER TABLE takes
        // an exclusive lock even with IF NOT EXISTS, and on these 26 M-row tables it waited behind the
        // running dashboard / summary queries until the 60 s timeout - which then skipped the rest of the
        // start-up (master data cache). Its own try so a failure here never skips the steps after it.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
            CREATE TABLE IF NOT EXISTS pcb_ntf_summaries (
                pid TEXT NOT NULL,
                station_id INT NOT NULL,
                first_test_time TIMESTAMPTZ NOT NULL,
                last_test_time TIMESTAMPTZ NOT NULL,
                test_count BIGINT NOT NULL,
                ng_count BIGINT NOT NULL,
                ever_ng BOOLEAN NOT NULL,
                updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                PRIMARY KEY (pid, station_id)
            );
            CREATE TABLE IF NOT EXISTS pcb_rty_summaries (
                pid TEXT PRIMARY KEY,
                first_test_time TIMESTAMPTZ NOT NULL,
                last_test_time TIMESTAMPTZ NOT NULL,
                station_count INT NOT NULL,
                test_count BIGINT NOT NULL,
                ng_count BIGINT NOT NULL,
                ever_ng BOOLEAN NOT NULL,
                updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
            );
            DO $ddl$
            DECLARE col RECORD;
            BEGIN
                -- Model of a PID-Station (job file and model id of its latest test) for reports by model;
                -- NG step and jig of the first NG of the PID-Station (NTF by NG step / by jig).
                FOR col IN SELECT * FROM (VALUES ('job_file', 'TEXT'), ('model_id', 'INT'),
                        ('first_ng_error_code', 'TEXT'), ('first_ng_channel_id', 'INT')) AS c(name, type)
                LOOP
                    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public'
                            AND table_name = 'pcb_ntf_summaries' AND column_name = col.name) THEN
                        EXECUTE format('ALTER TABLE pcb_ntf_summaries ADD COLUMN %I %s', col.name, col.type);
                    END IF;
                END LOOP;
                -- Indexes, including the first-test indexes for period cohorts (reports, dashboard).
                IF to_regclass('public.ix_pcb_ntf_summaries_station_ever_ng') IS NULL THEN
                    CREATE INDEX ix_pcb_ntf_summaries_station_ever_ng ON pcb_ntf_summaries (station_id, ever_ng);
                END IF;
                IF to_regclass('public.ix_pcb_rty_summaries_ever_ng') IS NULL THEN
                    CREATE INDEX ix_pcb_rty_summaries_ever_ng ON pcb_rty_summaries (ever_ng);
                END IF;
                IF to_regclass('public.ix_pcb_ntf_summaries_first_test') IS NULL THEN
                    CREATE INDEX ix_pcb_ntf_summaries_first_test ON pcb_ntf_summaries (first_test_time);
                END IF;
                IF to_regclass('public.ix_pcb_rty_summaries_first_test') IS NULL THEN
                    CREATE INDEX ix_pcb_rty_summaries_first_test ON pcb_rty_summaries (first_test_time);
                END IF;
            END
            $ddl$;
        ");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Quality summary tables could not be checked at start-up.");
        }

        // Ensure all missing ClickHouse master data tables and columns exist in PostgreSQL
        try
        {
            db.Database.SetCommandTimeout(60);
            var legacySchemaCurrent = await db.Database.SqlQueryRaw<bool>(@"
                SELECT (to_regclass('public.cpk_result_cache') IS NOT NULL
                    AND to_regclass('public.cpk_step_catalog') IS NOT NULL
                    AND EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema='public' AND table_name='pcb_results' AND column_name='file_path')
                    AND EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema='public' AND table_name='channels' AND column_name='cpk_step_name')
                    AND EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema='public' AND table_name='stations' AND column_name='cpk_job_file')) AS ""Value""
            ").SingleAsync();
            if (!legacySchemaCurrent)
            {
                await db.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS model_groups (
                    id SERIAL PRIMARY KEY,
                    buyer_id INT REFERENCES buyers(id) ON DELETE SET NULL,
                    name VARCHAR(100) NOT NULL,
                    remark TEXT,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );

                CREATE TABLE IF NOT EXISTS models (
                    id SERIAL PRIMARY KEY,
                    model_group_id INT REFERENCES model_groups(id) ON DELETE SET NULL,
                    name VARCHAR(100) NOT NULL,
                    remark TEXT,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );

                CREATE TABLE IF NOT EXISTS station_types (
                    id SERIAL PRIMARY KEY,
                    name VARCHAR(100) NOT NULL,
                    remark TEXT,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );

                CREATE TABLE IF NOT EXISTS device_types (
                    id SERIAL PRIMARY KEY,
                    name VARCHAR(100) NOT NULL,
                    remark TEXT,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );

                CREATE TABLE IF NOT EXISTS devices (
                    id SERIAL PRIMARY KEY,
                    channel_id INT NOT NULL REFERENCES channels(id) ON DELETE CASCADE,
                    device_type_id INT REFERENCES device_types(id) ON DELETE SET NULL,
                    name VARCHAR(100) NOT NULL,
                    model_partno VARCHAR(100),
                    serial_number VARCHAR(100),
                    status VARCHAR(20) NOT NULL DEFAULT 'OK',
                    calibration_date TIMESTAMPTZ,
                    calibration_due_date TIMESTAMPTZ,
                    calibration_status VARCHAR(50),
                    remark TEXT,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );

                ALTER TABLE stations ADD COLUMN IF NOT EXISTS model_group_id INT REFERENCES model_groups(id) ON DELETE SET NULL;
                ALTER TABLE stations ADD COLUMN IF NOT EXISTS station_type_id INT REFERENCES station_types(id) ON DELETE SET NULL;
                ALTER TABLE stations ADD COLUMN IF NOT EXISTS cpk_step_number INT;
                ALTER TABLE stations ADD COLUMN IF NOT EXISTS cpk_step_name VARCHAR(100);
                ALTER TABLE stations ADD COLUMN IF NOT EXISTS cpk_job_file VARCHAR(100);

                ALTER TABLE channels ADD COLUMN IF NOT EXISTS machine_partno VARCHAR(100);
                ALTER TABLE channels ADD COLUMN IF NOT EXISTS gmes_name VARCHAR(100);
                ALTER TABLE channels ADD COLUMN IF NOT EXISTS remark TEXT;
                ALTER TABLE channels ADD COLUMN IF NOT EXISTS cpk_step_number INT;
                ALTER TABLE channels ADD COLUMN IF NOT EXISTS cpk_step_name VARCHAR(100);

                ALTER TABLE pcb_results ADD COLUMN IF NOT EXISTS job_file VARCHAR(100);
                ALTER TABLE pcb_results ADD COLUMN IF NOT EXISTS model_id INT REFERENCES models(id) ON DELETE SET NULL;
                ALTER TABLE pcb_results ADD COLUMN IF NOT EXISTS buyer_id INT REFERENCES buyers(id) ON DELETE SET NULL;
                ALTER TABLE pcb_results ADD COLUMN IF NOT EXISTS fid VARCHAR(100);
                ALTER TABLE pcb_results ADD COLUMN IF NOT EXISTS pcba_partno VARCHAR(100);
                ALTER TABLE pcb_results ADD COLUMN IF NOT EXISTS start_time TIMESTAMPTZ;
                ALTER TABLE pcb_results ADD COLUMN IF NOT EXISTS end_time TIMESTAMPTZ;
                ALTER TABLE pcb_results ADD COLUMN IF NOT EXISTS test_time DOUBLE PRECISION;
                ALTER TABLE pcb_results ADD COLUMN IF NOT EXISTS file_path VARCHAR(500);

                CREATE TABLE IF NOT EXISTS cpk_step_catalog (
                    id BIGSERIAL PRIMARY KEY,
                    station_id INT NOT NULL REFERENCES stations(id) ON DELETE CASCADE,
                    step_number INT NOT NULL,
                    step_name VARCHAR(100) NOT NULL,
                    step_type VARCHAR(50),
                    job_file VARCHAR(100) NOT NULL DEFAULT '',
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    CONSTRAINT UX_cpk_step_catalog_station_number_name UNIQUE (station_id, step_number, step_name)
                );
                ALTER TABLE cpk_step_catalog ADD COLUMN IF NOT EXISTS job_file VARCHAR(100) NOT NULL DEFAULT '';
                ALTER TABLE cpk_step_catalog DROP CONSTRAINT IF EXISTS UX_cpk_step_catalog_station_number_name;
                CREATE UNIQUE INDEX IF NOT EXISTS UX_cpk_step_catalog_station_job_number_name
                    ON cpk_step_catalog (station_id, job_file, step_number, step_name);

                CREATE TABLE IF NOT EXISTS cpk_result_cache (
                    id BIGSERIAL PRIMARY KEY,
                    channel_id INT NOT NULL REFERENCES channels(id) ON DELETE CASCADE,
                    job_file VARCHAR(100) NOT NULL DEFAULT '',
                    step_number INT NOT NULL,
                    step_name VARCHAR(100) NOT NULL,
                    from_date TIMESTAMPTZ NOT NULL,
                    sample_count INT NOT NULL DEFAULT 0,
                    spec_min DOUBLE PRECISION,
                    spec_max DOUBLE PRECISION,
                    mean DOUBLE PRECISION,
                    standard_deviation DOUBLE PRECISION,
                    cpl DOUBLE PRECISION,
                    cpu DOUBLE PRECISION,
                    cpk DOUBLE PRECISION,
                    points_json JSONB NOT NULL DEFAULT '[]'::jsonb,
                    calculated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    CONSTRAINT UX_cpk_result_cache_key UNIQUE (channel_id, job_file, step_number, step_name, from_date)
                );

                ");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Notice during schema initialization / column synchronization.");
        }

        // Keep CPK cache schema independent from the legacy synchronization
        // batch. A failure in an unrelated ALTER TABLE must not prevent the
        // cache table from being available to the overview endpoint.
        try
        {
            db.Database.SetCommandTimeout(60);
            await db.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS cpk_result_cache (
                    id BIGSERIAL PRIMARY KEY,
                    channel_id INT NOT NULL REFERENCES channels(id) ON DELETE CASCADE,
                    job_file VARCHAR(100) NOT NULL DEFAULT '',
                    step_number INT NOT NULL,
                    step_name VARCHAR(100) NOT NULL,
                    from_date TIMESTAMPTZ NOT NULL,
                    sample_count INT NOT NULL DEFAULT 0,
                    spec_min DOUBLE PRECISION,
                    spec_max DOUBLE PRECISION,
                    mean DOUBLE PRECISION,
                    standard_deviation DOUBLE PRECISION,
                    cpl DOUBLE PRECISION,
                    cpu DOUBLE PRECISION,
                    cpk DOUBLE PRECISION,
                    points_json JSONB NOT NULL DEFAULT '[]'::jsonb,
                    calculated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE UNIQUE INDEX IF NOT EXISTS UX_cpk_result_cache_key
                    ON cpk_result_cache (channel_id, job_file, step_number, step_name, from_date);

                CREATE TABLE IF NOT EXISTS raw_cpk (
                    id BIGSERIAL PRIMARY KEY,
                    calculation_date DATE NOT NULL,
                    station_id INT NOT NULL REFERENCES stations(id) ON DELETE CASCADE,
                    channel_id INT NOT NULL REFERENCES channels(id) ON DELETE CASCADE,
                    job_file VARCHAR(100) NOT NULL,
                    step_number INT NOT NULL,
                    step_name VARCHAR(100) NOT NULL,
                    pid VARCHAR(100),
                    value DOUBLE PRECISION NOT NULL,
                    spec_min DOUBLE PRECISION NOT NULL,
                    spec_max DOUBLE PRECISION NOT NULL,
                    inspect_time TIMESTAMPTZ NOT NULL,
                    refreshed_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS IX_raw_cpk_daily_lookup
                    ON raw_cpk (calculation_date, channel_id, job_file, step_number, step_name, inspect_time DESC);

                CREATE TABLE IF NOT EXISTS cpk_result_history (
                    id BIGSERIAL PRIMARY KEY,
                    calculation_date DATE NOT NULL,
                    station_id INT NOT NULL REFERENCES stations(id) ON DELETE CASCADE,
                    channel_id INT NOT NULL REFERENCES channels(id) ON DELETE CASCADE,
                    job_file VARCHAR(100) NOT NULL,
                    step_number INT NOT NULL,
                    step_name VARCHAR(100) NOT NULL,
                    period_start TIMESTAMPTZ NOT NULL,
                    period_end TIMESTAMPTZ NOT NULL,
                    sample_count INT NOT NULL,
                    spec_min DOUBLE PRECISION,
                    spec_max DOUBLE PRECISION,
                    mean DOUBLE PRECISION,
                    standard_deviation DOUBLE PRECISION,
                    cpl DOUBLE PRECISION,
                    cpu DOUBLE PRECISION,
                    cpk DOUBLE PRECISION,
                    status VARCHAR(30) NOT NULL,
                    calculated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE UNIQUE INDEX IF NOT EXISTS UX_cpk_result_history_daily
                    ON cpk_result_history (calculation_date, channel_id, job_file, step_number, step_name);

                -- One row per (Channel, Job, Step): the latest N OK samples and
                -- the CPK computed from them. Maintained by CpkEngineService.
                CREATE TABLE IF NOT EXISTS cpk_current (
                    channel_id INT NOT NULL,
                    job_file TEXT NOT NULL,
                    step_number INT NOT NULL,
                    step_name TEXT NOT NULL,
                    station_id INT NOT NULL,
                    step_type TEXT,
                    sample_count INT NOT NULL,
                    spec_min DOUBLE PRECISION,
                    spec_max DOUBLE PRECISION,
                    mean DOUBLE PRECISION,
                    standard_deviation DOUBLE PRECISION,
                    cpl DOUBLE PRECISION,
                    cpu DOUBLE PRECISION,
                    cpk DOUBLE PRECISION,
                    status VARCHAR(30) NOT NULL,
                    sample_values DOUBLE PRECISION[] NOT NULL,
                    sample_pids TEXT[] NOT NULL,
                    sample_times TIMESTAMPTZ[] NOT NULL,
                    first_time TIMESTAMPTZ NOT NULL,
                    last_time TIMESTAMPTZ NOT NULL,
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    PRIMARY KEY (channel_id, job_file, step_number, step_name)
                );
                CREATE INDEX IF NOT EXISTS IX_cpk_current_station ON cpk_current (station_id);

                -- Engine data-format version; a bump rebuilds cpk_current once.
                CREATE TABLE IF NOT EXISTS cpk_engine_meta (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );

                -- Channels that already searched history older than the bootstrap
                -- window because they had no CPK (found = a study was recovered).
                CREATE TABLE IF NOT EXISTS cpk_fallback_state (
                    channel_id INT PRIMARY KEY,
                    found BOOLEAN NOT NULL,
                    checked_at TIMESTAMPTZ NOT NULL
                );

                -- Channels whose recent history (BootstrapDays) has been loaded.
                CREATE TABLE IF NOT EXISTS cpk_bootstrap_channel (
                    channel_id INT PRIMARY KEY,
                    completed_at TIMESTAMPTZ NOT NULL
                );

                -- Which (Station, history window) seeds of cpk_current are done (legacy).
                CREATE TABLE IF NOT EXISTS cpk_bootstrap_state (
                    station_id INT NOT NULL,
                    window_index INT NOT NULL,
                    completed_at TIMESTAMPTZ NOT NULL,
                    PRIMARY KEY (station_id, window_index)
                );
            ");
            logger.LogInformation("CPK result cache table is ready.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to initialize the independent CPK result cache table.");
        }

        db.Database.SetCommandTimeout(300);
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS improvements (
                    id BIGSERIAL PRIMARY KEY,
                    code VARCHAR(30) NOT NULL UNIQUE,
                    title VARCHAR(200) NOT NULL,
                    error_code VARCHAR(100) NOT NULL,
                    line_id INT REFERENCES lines(id) ON DELETE SET NULL,
                    station_id INT REFERENCES stations(id) ON DELETE SET NULL,
                    model_id INT REFERENCES models(id) ON DELETE SET NULL,
                    problem_description TEXT,
                    root_cause TEXT,
                    owner VARCHAR(120),
                    status VARCHAR(30) NOT NULL DEFAULT 'DRAFT',
                    baseline_start TIMESTAMPTZ NOT NULL,
                    baseline_end TIMESTAMPTZ NOT NULL,
                    tracking_start TIMESTAMPTZ NOT NULL,
                    tracking_end TIMESTAMPTZ NOT NULL,
                    target_reduction_percent DOUBLE PRECISION NOT NULL DEFAULT 0,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                ALTER TABLE improvements ADD COLUMN IF NOT EXISTS model_id INT REFERENCES models(id) ON DELETE SET NULL;
                DROP INDEX IF EXISTS IX_improvements_scope;
                CREATE INDEX IF NOT EXISTS IX_improvements_scope ON improvements(error_code, line_id, station_id, model_id);
                CREATE TABLE IF NOT EXISTS improvement_actions (
                    id BIGSERIAL PRIMARY KEY,
                    improvement_id BIGINT NOT NULL REFERENCES improvements(id) ON DELETE CASCADE,
                    description VARCHAR(300) NOT NULL,
                    owner VARCHAR(120),
                    status VARCHAR(30) NOT NULL DEFAULT 'TODO',
                    due_date TIMESTAMPTZ,
                    completed_at TIMESTAMPTZ,
                    evidence TEXT,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS IX_improvement_actions_parent ON improvement_actions(improvement_id, status);
                ALTER TABLE improvement_actions ADD COLUMN IF NOT EXISTS before_report TEXT;
                ALTER TABLE improvement_actions ADD COLUMN IF NOT EXISTS after_report TEXT;
                ALTER TABLE improvement_actions ADD COLUMN IF NOT EXISTS before_image_url VARCHAR(500);
                ALTER TABLE improvement_actions ADD COLUMN IF NOT EXISTS after_image_url VARCHAR(500);
                CREATE TABLE IF NOT EXISTS job_file_model_mappings (
                    id SERIAL PRIMARY KEY,
                    job_file VARCHAR(255) NOT NULL UNIQUE,
                    model_id INT NULL REFERENCES models(id) ON DELETE SET NULL,
                    remark TEXT,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                ALTER TABLE job_file_model_mappings ALTER COLUMN model_id DROP NOT NULL;
                ALTER TABLE job_file_model_mappings DROP CONSTRAINT IF EXISTS job_file_model_mappings_model_id_fkey;
                ALTER TABLE job_file_model_mappings ADD CONSTRAINT job_file_model_mappings_model_id_fkey
                    FOREIGN KEY (model_id) REFERENCES models(id) ON DELETE SET NULL;
                CREATE INDEX IF NOT EXISTS IX_job_file_model_mappings_model ON job_file_model_mappings(model_id);
                CREATE TABLE IF NOT EXISTS invalid_pcb_results (
                    id BIGSERIAL PRIMARY KEY,
                    fingerprint VARCHAR(64) NOT NULL UNIQUE,
                    pid VARCHAR(100),
                    channel_id INT,
                    raw_result VARCHAR(100),
                    start_time TIMESTAMPTZ,
                    reason VARCHAR(300) NOT NULL,
                    payload_json JSONB NOT NULL,
                    status VARCHAR(20) NOT NULL DEFAULT 'OPEN',
                    occurrence_count INT NOT NULL DEFAULT 1,
                    first_seen_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    last_seen_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    resolved_at TIMESTAMPTZ,
                    resolution_note TEXT
                );
                CREATE INDEX IF NOT EXISTS IX_invalid_pcb_results_status_seen
                    ON invalid_pcb_results(status, last_seen_at DESC);
                CREATE TABLE IF NOT EXISTS pcb_analytics_daily (
                    bucket_date DATE NOT NULL,
                    station_id INT NOT NULL,
                    channel_id INT NOT NULL,
                    result VARCHAR(10) NOT NULL,
                    error_code VARCHAR(100) NOT NULL DEFAULT '',
                    job_file VARCHAR(255) NOT NULL DEFAULT '',
                    model_id INT NOT NULL DEFAULT 0,
                    total_count BIGINT NOT NULL,
                    PRIMARY KEY (bucket_date, station_id, channel_id, result, error_code, job_file, model_id)
                );
                CREATE INDEX IF NOT EXISTS IX_pcb_analytics_daily_date ON pcb_analytics_daily(bucket_date);

                CREATE OR REPLACE FUNCTION update_pcb_analytics_daily() RETURNS TRIGGER AS $rollup$
                DECLARE old_date DATE; new_date DATE;
                BEGIN
                    -- inspect_time holds the factory clock with a UTC marker. A bare ::date would
                    -- convert it with the session TimeZone (Asia/Bangkok) and put 17:00-24:00 into
                    -- the next day, so the wall-clock day is taken in UTC.
                    -- A job change (error code CHANGE_JOB / CHANGE.JOB.) is not a test: it is never
                    -- counted in Re-test, NTF or RTY, so it never enters the rollup.
                    IF TG_OP IN ('UPDATE', 'DELETE') AND COALESCE(OLD.error_code, '') !~* 'CHANGE[_.]JOB' THEN
                        old_date := (OLD.inspect_time AT TIME ZONE 'UTC')::date;
                        UPDATE pcb_analytics_daily SET total_count = total_count - 1
                        WHERE bucket_date = old_date AND station_id = OLD.station_id AND channel_id = OLD.channel_id
                          AND result = OLD.result AND error_code = COALESCE(OLD.error_code, '')
                          AND job_file = COALESCE(OLD.job_file, '') AND model_id = COALESCE(OLD.model_id, 0);
                        -- Only the row just decremented (primary key): a table-wide
                        -- 'total_count <= 0' scan made every UPDATE/DELETE take ~0.2 s.
                        DELETE FROM pcb_analytics_daily
                        WHERE bucket_date = old_date AND station_id = OLD.station_id AND channel_id = OLD.channel_id
                          AND result = OLD.result AND error_code = COALESCE(OLD.error_code, '')
                          AND job_file = COALESCE(OLD.job_file, '') AND model_id = COALESCE(OLD.model_id, 0)
                          AND total_count <= 0;
                    END IF;
                    IF TG_OP IN ('UPDATE', 'INSERT') AND COALESCE(NEW.error_code, '') !~* 'CHANGE[_.]JOB' THEN
                        new_date := (NEW.inspect_time AT TIME ZONE 'UTC')::date;
                        INSERT INTO pcb_analytics_daily
                            (bucket_date, station_id, channel_id, result, error_code, job_file, model_id, total_count)
                        VALUES (new_date, NEW.station_id, NEW.channel_id, NEW.result,
                            COALESCE(NEW.error_code, ''), COALESCE(NEW.job_file, ''), COALESCE(NEW.model_id, 0), 1)
                        ON CONFLICT (bucket_date, station_id, channel_id, result, error_code, job_file, model_id)
                        DO UPDATE SET total_count = pcb_analytics_daily.total_count + 1;
                    END IF;
                    RETURN COALESCE(NEW, OLD);
                END;
                $rollup$ LANGUAGE plpgsql;
                DROP TRIGGER IF EXISTS trg_pcb_analytics_daily ON pcb_results;
                CREATE TRIGGER trg_pcb_analytics_daily
                    AFTER INSERT OR UPDATE OR DELETE ON pcb_results
                    FOR EACH ROW EXECUTE FUNCTION update_pcb_analytics_daily();

                DO $backfill$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pcb_analytics_daily LIMIT 1) THEN
                        INSERT INTO pcb_analytics_daily
                            (bucket_date, station_id, channel_id, result, error_code, job_file, model_id, total_count)
                        SELECT (inspect_time AT TIME ZONE 'UTC')::date, station_id, channel_id, result,
                            COALESCE(error_code, ''), COALESCE(job_file, ''), COALESCE(model_id, 0), COUNT(*)
                        FROM pcb_results
                        WHERE COALESCE(error_code, '') !~* 'CHANGE[_.]JOB'
                        GROUP BY (inspect_time AT TIME ZONE 'UTC')::date, station_id, channel_id, result,
                            COALESCE(error_code, ''), COALESCE(job_file, ''), COALESCE(model_id, 0);
                    END IF;
                    -- Job changes are not tests (rows written before this rule existed).
                    DELETE FROM pcb_analytics_daily WHERE error_code ~* 'CHANGE[_.]JOB';
                END;
                $backfill$;
            ");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to initialize improvement tracking tables.");
        }
        finally
        {
            db.Database.SetCommandTimeout(60);
        }

        // PC monitoring: latest state of each Backup_Log2 PC and simple key/value settings.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS machine_status (
                    mac_key VARCHAR(32) PRIMARY KEY,
                    mac_address VARCHAR(50),
                    channel_id INT,
                    hostname VARCHAR(100),
                    ip_address VARCHAR(200),
                    os_version VARCHAR(200),
                    app_version VARCHAR(50),
                    current_model VARCHAR(200),
                    log_type VARCHAR(200),
                    log_folders TEXT,
                    app_status VARCHAR(50),
                    cpu_percent DOUBLE PRECISION,
                    ram_total_mb INT,
                    ram_used_mb INT,
                    disk_drive VARCHAR(20),
                    disk_total_gb DOUBLE PRECISION,
                    disk_free_gb DOUBLE PRECISION,
                    app_started_at TIMESTAMPTZ,
                    last_upload_at TIMESTAMPTZ,
                    is_connected BOOLEAN NOT NULL DEFAULT FALSE,
                    is_legacy BOOLEAN NOT NULL DEFAULT TRUE,
                    connected_at TIMESTAMPTZ,
                    disconnected_at TIMESTAMPTZ,
                    last_seen_at TIMESTAMPTZ,
                    last_telemetry_at TIMESTAMPTZ
                );
                CREATE INDEX IF NOT EXISTS IX_machine_status_channel ON machine_status(channel_id);
                -- PC clock drift (telemetry local_time); added only when missing.
                DO $clock$ BEGIN
                    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public'
                            AND table_name = 'machine_status' AND column_name = 'clock_offset_seconds') THEN
                        ALTER TABLE machine_status ADD COLUMN clock_offset_seconds DOUBLE PRECISION;
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public'
                            AND table_name = 'machine_status' AND column_name = 'disks_json') THEN
                        ALTER TABLE machine_status ADD COLUMN disks_json TEXT;
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public'
                            AND table_name = 'machine_status' AND column_name = 'connected_ip') THEN
                        ALTER TABLE machine_status ADD COLUMN connected_ip VARCHAR(64);
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public'
                            AND table_name = 'machine_status' AND column_name = 'cpu_name') THEN
                        ALTER TABLE machine_status ADD COLUMN cpu_name VARCHAR(200);
                    END IF;
                END $clock$;
                CREATE TABLE IF NOT EXISTS app_settings (
                    key VARCHAR(100) PRIMARY KEY,
                    value TEXT,
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                -- Disk clean-up: latest report of each PC (settings are in app_settings 'diskcleanup.config').
                CREATE TABLE IF NOT EXISTS disk_cleanup_reports (
                    mac_key VARCHAR(32) PRIMARY KEY,
                    mac_address VARCHAR(50),
                    hostname VARCHAR(100),
                    kind VARCHAR(20),
                    ran_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    received_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    -- No braces in this SQL: ExecuteSqlRaw runs it through string.Format.
                    report_json TEXT NOT NULL,
                    warning TEXT,
                    last_cleanup_at TIMESTAMPTZ,
                    last_cleanup_files INT,
                    last_cleanup_bytes BIGINT
                );
                -- Connections do not survive a server restart; PCs reconnect and mark themselves again.
                UPDATE machine_status SET is_connected = FALSE, disconnected_at = NOW() WHERE is_connected;
            ");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to initialize PC monitoring tables.");
        }

        // Pin/Fakra maintenance: jig/BOM config, model map and replacement history.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS pin_parts (
                    id SERIAL PRIMARY KEY,
                    code VARCHAR(50) NOT NULL UNIQUE,
                    name VARCHAR(100) NOT NULL,
                    category VARCHAR(20) NOT NULL DEFAULT 'pin',
                    default_lifetime INT NOT NULL DEFAULT 0,
                    enabled BOOLEAN NOT NULL DEFAULT TRUE,
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE TABLE IF NOT EXISTS station_jigs (
                    id BIGSERIAL PRIMARY KEY,
                    station_id INT NOT NULL REFERENCES stations(id) ON DELETE CASCADE,
                    name VARCHAR(100) NOT NULL,
                    scope VARCHAR(20) NOT NULL DEFAULT 'body',
                    enabled BOOLEAN NOT NULL DEFAULT TRUE,
                    note TEXT,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    CONSTRAINT UX_station_jigs_station_name UNIQUE (station_id, name)
                );
                CREATE TABLE IF NOT EXISTS station_jig_models (
                    id BIGSERIAL PRIMARY KEY,
                    station_jig_id BIGINT NOT NULL REFERENCES station_jigs(id) ON DELETE CASCADE,
                    model_id INT NOT NULL REFERENCES models(id) ON DELETE CASCADE,
                    CONSTRAINT UX_station_jig_models UNIQUE (station_jig_id, model_id)
                );
                CREATE TABLE IF NOT EXISTS station_jig_bom (
                    id BIGSERIAL PRIMARY KEY,
                    station_jig_id BIGINT NOT NULL REFERENCES station_jigs(id) ON DELETE CASCADE,
                    pin_part_id INT NOT NULL REFERENCES pin_parts(id),
                    quantity INT NOT NULL DEFAULT 1,
                    lifetime_override INT,
                    enabled BOOLEAN NOT NULL DEFAULT TRUE,
                    note TEXT,
                    CONSTRAINT UX_station_jig_bom UNIQUE (station_jig_id, pin_part_id)
                );
                CREATE TABLE IF NOT EXISTS pin_reset_events (
                    id BIGSERIAL PRIMARY KEY,
                    channel_id INT NOT NULL REFERENCES channels(id) ON DELETE CASCADE,
                    station_jig_id BIGINT NOT NULL REFERENCES station_jigs(id) ON DELETE CASCADE,
                    pin_part_id INT NOT NULL REFERENCES pin_parts(id),
                    reset_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    baseline_count BIGINT NOT NULL DEFAULT 0,
                    operator VARCHAR(120),
                    source VARCHAR(20) NOT NULL DEFAULT 'web',
                    note TEXT,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS IX_pin_reset_events_item_time
                    ON pin_reset_events (channel_id, station_jig_id, pin_part_id, reset_at);
                INSERT INTO pin_parts (code, name, category, default_lifetime) VALUES
                    ('pin_main', 'Pin main', 'pin', 20000),
                    ('fakra', 'Fakra main', 'fakra', 70000),
                    ('pin_nad', 'Pin NAD', 'pin', 100000)
                ON CONFLICT (code) DO NOTHING;
            ");

            // Counting 'used since last reset' scans pcb_results by channel over time. The
            // composite index makes it an index-range scan instead of a 32 M-row filter.
            // CONCURRENTLY builds online (no write lock) and must run in its own command
            // (it cannot run inside the implicit multi-statement transaction above).
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE INDEX CONCURRENTLY IF NOT EXISTS IX_pcb_results_channel_inspect " +
                    "ON pcb_results (channel_id, inspect_time);");
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "pcb_results(channel_id, inspect_time) index could not be built at start-up (pin maintenance will still work, slower).");
            }
            logger.LogInformation("Pin maintenance tables are ready.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to initialize pin maintenance tables.");
        }

        logger.LogInformation("PostgreSQL Database initialized successfully.");

        var masterDataService = app.Services.GetRequiredService<IMasterDataService>();
        await masterDataService.SeedDefaultDataIfEmptyAsync();
        await masterDataService.RefreshCacheAsync();
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "An error occurred while initializing the database.");
    }

    // Schema auth (accounts) after EnsureCreated: EnsureCreated only builds the tables when the
    // database has none, so auth tables must not exist before it on a fresh database.
    // Own try inside, never blocks the rest of the start-up.
    await app.EnsureAuthSchemaAsync(logger);
}

app.Run();
return 0;
