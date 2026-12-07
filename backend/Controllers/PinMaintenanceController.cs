using Microsoft.AspNetCore.Mvc;
using PMSystem2.Api.Models;
using PMSystem2.Api.Services;

namespace PMSystem2.Api.Controllers
{
    [ApiController]
    [Route("api/v1/pin-maintenance")]
    [Route("api/pin-maintenance")]
    public class PinMaintenanceController : ControllerBase
    {
        private readonly IPinMaintenanceService _svc;
        public PinMaintenanceController(IPinMaintenanceService svc) => _svc = svc;

        [HttpGet("status")]
        public async Task<ActionResult<List<PinWearStatusDto>>> GetStatus(
            [FromQuery] int? lineId, [FromQuery] int? stationId, [FromQuery] int? channelId, [FromQuery] string? state)
            => Ok(await _svc.GetStatusAsync(lineId, stationId, channelId, state));

        [HttpPost("reset")]
        public async Task<ActionResult<PinWearStatusDto>> Reset([FromBody] ResetPinRequest req)
        {
            try { return Ok(await _svc.ResetAsync(req)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("history")]
        public async Task<ActionResult<List<PinResetEventDto>>> GetHistory(
            [FromQuery] int? lineId, [FromQuery] int? stationId, [FromQuery] int? channelId,
            [FromQuery] string? pinCode, [FromQuery] DateTime? from, [FromQuery] DateTime? to)
            => Ok(await _svc.GetHistoryAsync(lineId, stationId, channelId, pinCode, from, to));

        [HttpGet("parts")]
        public async Task<ActionResult<List<PinPartDto>>> GetParts() => Ok(await _svc.GetPartsAsync());

        [HttpPut("parts/{id:int}")]
        public async Task<ActionResult<PinPartDto>> UpdatePart(int id, [FromBody] UpdatePinPartRequest req)
        {
            try { return Ok(await _svc.UpdatePartAsync(id, req)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("stations/{stationId:int}/jigs")]
        public async Task<ActionResult<List<StationJigDto>>> GetStationJigs(int stationId)
            => Ok(await _svc.GetStationJigsAsync(stationId));

        [HttpPost("jigs")]
        public async Task<ActionResult<StationJigDto>> UpsertJig([FromBody] UpsertStationJigRequest req)
        {
            try { return Ok(await _svc.UpsertJigAsync(req)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpDelete("jigs/{id:long}")]
        public async Task<IActionResult> DeleteJig(long id) { await _svc.DeleteJigAsync(id); return NoContent(); }

        [HttpPut("jigs/{id:long}/models")]
        public async Task<IActionResult> SetJigModels(long id, [FromBody] List<int> modelIds)
        {
            await _svc.SetJigModelsAsync(id, modelIds ?? new List<int>());
            return NoContent();
        }

        [HttpPost("bom")]
        public async Task<ActionResult<StationJigBomDto>> UpsertBom([FromBody] UpsertStationJigBomRequest req)
        {
            try { return Ok(await _svc.UpsertJigBomAsync(req)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpDelete("bom/{id:long}")]
        public async Task<IActionResult> DeleteBom(long id) { await _svc.DeleteJigBomAsync(id); return NoContent(); }

        [HttpPost("seed-jigs")]
        public async Task<IActionResult> SeedJigs() => Ok(new { created = await _svc.SeedScaffoldAsync() });

        [HttpPost("bootstrap")]
        public async Task<IActionResult> Bootstrap() => Ok(new { inserted = await _svc.BootstrapAsync() });
    }
}
