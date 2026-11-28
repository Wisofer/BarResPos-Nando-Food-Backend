namespace BarRestPOS.Services.IServices;

public interface IPosRealtimeNotifier
{
    Task NotifyAsync(IEnumerable<string> topics, string? sourcePath = null);
}
