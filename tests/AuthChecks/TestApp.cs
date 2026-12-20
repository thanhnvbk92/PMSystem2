using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PMSystem2.Api.Auth;

namespace AuthChecks;

/// <summary>
/// App tối thiểu chạy trên TestServer: cookie auth thật + AccessMiddleware + endpoint giả gắn attribute.
/// Cổng / IP cục bộ / IP gọi lấy từ header X-Test-Port / X-Test-Local / X-Test-Remote.
/// </summary>
public sealed class TestApp : IAsyncDisposable
{
    public required WebApplication App { get; init; }
    public required HttpClient Http { get; init; }
    public required StoreFixture F { get; init; }
    public CookieContainer Cookies { get; } = new();
    public PortOptions Ports => App.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PortOptions>>().Value;

    private static readonly Uri Base = new("http://localhost/");

    public static async Task<TestApp> CreateAsync(StoreFixture f, Action<PortOptions>? ports = null,
        Action<AuthOptions>? auth = null, Action<WebApplication>? map = null, Action<IServiceCollection>? services = null)
    {
        var b = WebApplication.CreateBuilder();
        b.WebHost.UseTestServer();
        b.Logging.ClearProviders();
        b.Services.AddSingleton(f.Store);
        b.Services.AddSingleton<TimeProvider>(f.Clock);
        b.Services.Configure<PortOptions>(o => ports?.Invoke(o));
        b.Services.Configure<AuthOptions>(o => auth?.Invoke(o));
        b.Services.AddPms2AccessCore();
        services?.Invoke(b.Services);

        var app = b.Build();
        app.Use(async (ctx, next) =>
        {
            var h = ctx.Request.Headers;
            ctx.Connection.LocalPort = int.TryParse(h["X-Test-Port"], out var p) ? p : 5100;
            ctx.Connection.LocalIpAddress = IPAddress.Parse(h["X-Test-Local"].FirstOrDefault() ?? "10.7.12.61");
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(h["X-Test-Remote"].FirstOrDefault() ?? "10.7.1.5");
            await next();
        });
        app.UseRouting();
        app.UseAuthentication();
        app.UseMiddleware<AccessMiddleware>();

        app.MapGet("/m", () => "m").WithMetadata(new MachineApiAttribute());
        app.MapGet("/v", () => "v").WithMetadata(new RequirePermissionAttribute(PermLevel.View, "cpk"));
        app.MapPost("/e", () => "e").WithMetadata(new RequirePermissionAttribute(PermLevel.Edit, "cpk"));
        app.MapGet("/l", () => "l").WithMetadata(new RequireLoginAttribute());
        app.MapGet("/n", () => "n");
        app.MapPost("/p", async (HttpContext ctx, LoginBody body, AuthStore store, TimeProvider clock) =>
        {
            var r = await store.LoginAsync(body.Username, body.Password);
            if (r.Status != LoginStatus.Ok) return Results.Json(new { code = r.Status.ToString() }, statusCode: 401);
            await CookieSetup.SignInAsync(ctx, r.User!, clock.GetUtcNow());
            return Results.Ok();
        }).WithMetadata(new PublicApiAttribute());
        app.MapPost("/api/auth/change-password", () => "cp");
        map?.Invoke(app);

        await app.StartAsync();
        return new TestApp { App = app, Http = app.GetTestClient(), F = f };
    }

    public record LoginBody(string Username, string Password);

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, int port = 5100,
        string remote = "10.7.1.5", string local = "10.7.12.61", object? json = null, bool csrf = true,
        IDictionary<string, string>? headers = null)
    {
        var req = new HttpRequestMessage(method, new Uri(Base, path));
        req.Headers.Add("X-Test-Port", port.ToString());
        req.Headers.Add("X-Test-Remote", remote);
        req.Headers.Add("X-Test-Local", local);
        if (csrf) req.Headers.Add("X-PMS2", "1");
        foreach (var (k, v) in headers ?? new Dictionary<string, string>()) req.Headers.Add(k, v);
        var cookie = Cookies.GetCookieHeader(Base);
        if (cookie.Length > 0) req.Headers.Add("Cookie", cookie);
        if (json != null) req.Content = JsonContent.Create(json);
        var resp = await Http.SendAsync(req);
        if (resp.Headers.TryGetValues("Set-Cookie", out var sets))
            foreach (var s in sets) Cookies.SetCookies(Base, s);
        return resp;
    }

    public Task<HttpResponseMessage> GetAsync(string path, int port = 5100, string remote = "10.7.1.5") =>
        SendAsync(HttpMethod.Get, path, port, remote);

    public async Task<HttpStatusCode> LoginAsync(string username, string password = StoreFixture.Pw) =>
        (await SendAsync(HttpMethod.Post, "/p", json: new LoginBody(username, password))).StatusCode;

    public void Logout()
    {
        foreach (Cookie c in Cookies.GetCookies(Base)) c.Expired = true;
    }

    public static async Task<string?> CodeOf(HttpResponseMessage r)
    {
        try { return (await r.Content.ReadFromJsonAsync<ErrorBody>())?.Code; }
        catch { return null; }
    }

    public record ErrorBody(string Code, string Message);

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
    }
}
