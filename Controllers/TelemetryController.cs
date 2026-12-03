using BarRestPOS.Models.Api;
using BarRestPOS.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BarRestPOS.Controllers;

[ApiController]
[Route("api/v1/telemetry")]
public class TelemetryController : ControllerBase
{
    private readonly TelegramErrorNotifier _notifier;

    public TelemetryController(TelegramErrorNotifier notifier)
    {
        _notifier = notifier;
    }

    public sealed class ClientErrorRequest
    {
        public string? Source { get; set; }
        public string? Message { get; set; }
        public string? Details { get; set; }
        public string? Path { get; set; }
        public string? UserAgent { get; set; }
    }

    [HttpPost("client-error")]
    [AllowAnonymous]
    public IActionResult ReportClientError([FromBody] ClientErrorRequest? request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Message))
            return BadRequest(new ApiResponse<object> { Success = false, Message = "Mensaje requerido." });

        var user = User?.Identity?.IsAuthenticated == true ? User.Identity.Name : null;
        var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        var details = $"Ruta: {request.Path ?? "/"}\nIP cliente: {remoteIp ?? "-"}\n{request.Details}".Trim();

        _ = Task.Run(() => _notifier.NotifyAsync(
            string.IsNullOrWhiteSpace(request.Source) ? "MOVIL/WEB" : request.Source!,
            request.Message!,
            details,
            user));

        return Ok(new ApiResponse<object> { Success = true, Message = "Reporte recibido." });
    }
}
