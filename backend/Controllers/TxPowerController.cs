using Microsoft.AspNetCore.Mvc;
using PMSystem2.Api.Services;
using PMSystem2.Api.Auth;

namespace PMSystem2.Api.Controllers;

/// <summary>TxPower dispersion by band (how spread out the measured TxPower is for each band).</summary>
[ApiController]
[Route("api/v1/production/txpower")]
[Route("api/production/txpower")]
public sealed class TxPowerController : ControllerBase
{
    private readonly TxPowerAnalysisService _service;

    public TxPowerController(TxPowerAnalysisService service) => _service = service;

    [RequirePermission(PermLevel.View, "txpower")]
    [HttpGet("dispersion")]
    public async Task<ActionResult<TxPowerDispersionDto>> GetDispersion(
        [FromQuery] int? lineId = null, [FromQuery] int? stationId = null, [FromQuery] int? channelId = null,
        [FromQuery] DateTime? startDate = null, [FromQuery] DateTime? endDate = null, CancellationToken ct = default)
    {
        return Ok(await _service.GetDispersionAsync(lineId, stationId, channelId, startDate, endDate, ct));
    }
}
