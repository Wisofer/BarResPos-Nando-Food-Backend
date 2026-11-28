using BarRestPOS.Hubs;
using BarRestPOS.Services.IServices;
using Microsoft.AspNetCore.SignalR;

namespace BarRestPOS.Services;

public class PosRealtimeNotifier : IPosRealtimeNotifier
{
    private readonly IHubContext<PosHub> _hubContext;
    private readonly ILogger<PosRealtimeNotifier> _logger;

    public PosRealtimeNotifier(IHubContext<PosHub> hubContext, ILogger<PosRealtimeNotifier> logger)
    {
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task NotifyAsync(IEnumerable<string> topics, string? sourcePath = null)
    {
        var topicList = topics
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (topicList.Length == 0)
            return;

        try
        {
            var payload = new
            {
                topics = topicList,
                source = sourcePath ?? string.Empty,
                timestampUtc = DateTime.UtcNow
            };
            await _hubContext.Clients.All.SendAsync("PosUpdated", payload);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "No se pudo emitir notificación SignalR para {Topics}", string.Join(",", topicList));
        }
    }
}
