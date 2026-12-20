using Microsoft.AspNetCore.Mvc;
using PMSystem2.Api.Models;
using PMSystem2.Api.Services;
using PMSystem2.Api.Auth;

namespace PMSystem2.Api.Controllers
{
    [ApiController]
    [Route("api/v1/pin-maintenance")]
    [Route("api/pin-maintenance")]
    public class PinMaintenanceController : ControllerBase
    {
        private readonly IPinMaintenanceService _svc;
        public PinMaintenanceController(IPinMaintenanceService svc) => _svc = svc;

        [RequirePermission(PermLevel.View, "pin-maintenance", "pin-maintenance-config")]
        [HttpGet("status")]
        public async Task<ActionResult<List<PinWearStatusDto>>> GetStatus(
            [FromQuery] int? lineId, [FromQuery] int? stationId, [FromQuery] int? channelId, [FromQuery] string? state)
            => Ok(await _svc.GetStatusAsync(lineId, stationId, channelId, state));

        [RequirePermission(PermLevel.Edit, "pin-maintenance")]
        [HttpPost("reset")]
        public async Task<ActionResult<PinWearStatusDto>> Reset([FromBody] ResetPinRequest req)
        {
            try { return Ok(await _svc.ResetAsync(req)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [RequirePermission(PermLevel.View, "pin-maintenance", "pin-maintenance-config")]
        [HttpGet("history")]
        public async Task<ActionResult<List<PinResetEventDto>>> GetHistory(
            [FromQuery] int? lineId, [FromQuery] int? stationId, [FromQuery] int? channelId,
            [FromQuery] string? pinCode, [FromQuery] DateTime? from, [FromQuery] DateTime? to)
            => Ok(await _svc.GetHistoryAsync(lineId, stationId, channelId, pinCode, from, to));

        [RequirePermission(PermLevel.View, "pin-maintenance", "pin-maintenance-config")]
        [HttpGet("parts")]
        public async Task<ActionResult<List<PinPartDto>>> GetParts() => Ok(await _svc.GetPartsAsync());

        [RequirePermission(PermLevel.Edit, "pin-maintenance-config")]
        [HttpPut("parts/{id:int}")]
        public async Task<ActionResult<PinPartDto>> UpdatePart(int id, [FromBody] UpdatePinPartRequest req)
        {
            try { return Ok(await _svc.UpdatePartAsync(id, req)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [RequirePermission(PermLevel.View, "pin-maintenance", "pin-maintenance-config")]
        [HttpGet("stations/{stationId:int}/jigs")]
        public async Task<ActionResult<List<StationJigDto>>> GetStationJigs(int stationId)
            => Ok(await _svc.GetStationJigsAsync(stationId));

        [RequirePermission(PermLevel.Edit, "pin-maintenance-config")]
        [HttpPost("jigs")]
        public async Task<ActionResult<StationJigDto>> UpsertJig([FromBody] UpsertStationJigRequest req)
        {
            try { return Ok(await _svc.UpsertJigAsync(req)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [RequirePermission(PermLevel.Edit, "pin-maintenance-config")]
        [HttpDelete("jigs/{id:long}")]
        public async Task<IActionResult> DeleteJig(long id) { await _svc.DeleteJigAsync(id); return NoContent(); }

        [RequirePermission(PermLevel.Edit, "pin-maintenance-config")]
        [HttpPut("jigs/{id:long}/models")]
        public async Task<IActionResult> SetJigModels(long id, [FromBody] List<int> modelIds)
        {
            await _svc.SetJigModelsAsync(id, modelIds ?? new List<int>());
            return NoContent();
        }

        [RequirePermission(PermLevel.Edit, "pin-maintenance-config")]
        [HttpPost("bom")]
        public async Task<ActionResult<StationJigBomDto>> UpsertBom([FromBody] UpsertStationJigBomRequest req)
        {
            try { return Ok(await _svc.UpsertJigBomAsync(req)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [RequirePermission(PermLevel.Edit, "pin-maintenance-config")]
        [HttpDelete("bom/{id:long}")]
        public async Task<IActionResult> DeleteBom(long id) { await _svc.DeleteJigBomAsync(id); return NoContent(); }

        [RequirePermission(PermLevel.Edit, "pin-maintenance-config")]
        [HttpPost("seed-jigs")]
        public async Task<IActionResult> SeedJigs() => Ok(new { created = await _svc.SeedScaffoldAsync() });

        [RequirePermission(PermLevel.Edit, "pin-maintenance-config")]
        [HttpPost("bootstrap")]
        public async Task<IActionResult> Bootstrap() => Ok(new { inserted = await _svc.BootstrapAsync() });
    }
}
