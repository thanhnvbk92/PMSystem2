using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using PMSystem2.Api.Hubs;
using PMSystem2.Api.Services;
using PMSystem2.Api.Auth;

namespace PMSystem2.Api.Controllers;

/// <summary>PCs to share the log folders on: one channel / several channels / a station / a line / all.</summary>
public sealed class ShareLogFoldersRequest
{
    public List<int>? ChannelIds { get; set; }
    public int? ChannelId { get; set; }
    public int? StationId { get; set; }
    public int? LineId { get; set; }
}

/// <summary>
/// "Share thư mục log": on every online PC of the scope, shares the parent folder of each of its log
/// folders (name = folder name), read only, for everyone without a password. Each PC gets its own
/// script (its own folders) through the "system.cmd" command; the output comes back as the command report.
/// </summary>
[ApiController]
[Route("api/v1/commands")]
[Route("api/commands")]
public sealed class LogShareController : ControllerBase
{
    private readonly MachineStatusService _machines;
    private readonly IMasterDataService _masterData;
    private readonly IHubContext<CommandHub, ICommandClient> _hub;
    private readonly ILogger<LogShareController> _logger;

    public LogShareController(MachineStatusService machines, IMasterDataService masterData,
        IHubContext<CommandHub, ICommandClient> hub, ILogger<LogShareController> logger)
    {
        _machines = machines;
        _masterData = masterData;
        _hub = hub;
        _logger = logger;
    }

    [RequirePermission(PermLevel.Edit, Permissions.MachineControl)]
    [HttpPost("share-log-folders")]
    public async Task<IActionResult> ShareLogFolders([FromBody] ShareLogFoldersRequest request)
    {
        var channels = await _masterData.GetChannelsAsync();
        var inScope = channels.Where(c =>
                request.ChannelIds is { Count: > 0 } ? request.ChannelIds.Contains(c.Id)
                : request.ChannelId is > 0 ? c.Id == request.ChannelId
                : request.StationId is > 0 ? c.StationId == request.StationId
                : request.LineId is > 0 ? c.LineId == request.LineId
                : true)
            .ToDictionary(c => c.Id);

        var sent = new List<object>();
        var skipped = new List<object>();
        foreach (var pc in await _machines.GetAllAsync())
        {
            if (pc.ChannelId is not int channelId || !inScope.TryGetValue(channelId, out var channel)) continue;
            var label = $"{channel.LineName} / {channel.StationName} / {channel.Name}";
            if (!pc.IsOnline) { skipped.Add(new { channelId, label, reason = "PC offline" }); continue; }
            var folders = LogShareScript.FoldersToShare(pc.LogFolders);
            if (folders.Count == 0) { skipped.Add(new { channelId, label, reason = "PC chưa báo thư mục log" }); continue; }

            var envelope = new CommandEnvelope
            {
                Command = "system.cmd",
                Data = new
                {
                    command_line = LogShareScript.CommandLine(folders),
                    timeout_seconds = 180,
                    run_as_admin = true,
                    show_window = false
                }
            };
            await _hub.Clients.Group($"MAC_{pc.MacKey}").ReceiveCommand(envelope);
            sent.Add(new
            {
                channelId,
                label,
                commandId = envelope.CommandId,
                ip = pc.ConnectedIp,
                shares = folders.Select(f => new { path = f, unc = pc.ConnectedIp == null ? null : $@"\\{pc.ConnectedIp}\{Path.GetFileName(f)}" })
            });
        }
        _logger.LogInformation("[CommandAPI] share-log-folders sent to {Sent} PC(s), {Skipped} skipped.", sent.Count, skipped.Count);
        return Ok(new { sent, skipped });
    }
}
