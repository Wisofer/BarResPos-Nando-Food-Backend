using System.Collections.Concurrent;
using System.Net.Http.Json;

namespace BarRestPOS.Services;

public class TelegramErrorNotifier
{
    private const string DefaultBotToken = "9151732057:AAH-CuTH_seFBkpLAjMAUHMiaV-hwEnU3GQ";
    private const string DefaultChatId = "7733532802";
    private static readonly TimeSpan DedupWindow = TimeSpan.FromSeconds(60);

    private readonly string _botToken;
    private readonly string _chatId;
    private readonly HttpClient _httpClient;
    private readonly ConcurrentDictionary<string, DateTime> _lastSent = new();

    public TelegramErrorNotifier(IConfiguration configuration)
    {
        _botToken = (configuration["Telegram:BotToken"] ?? DefaultBotToken).Trim();
        _chatId = (configuration["Telegram:ChatId"] ?? DefaultChatId).Trim();
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    }

    public async Task NotifyAsync(string source, string message, string? details = null, string? user = null)
    {
        if (string.IsNullOrEmpty(_botToken) || string.IsNullOrEmpty(_chatId))
            return;

        var safeSource = Truncate(source, 60);
        var safeMessage = Truncate(message, 500);
        var dedupKey = $"{safeSource}:{safeMessage}";
        var now = DateTime.UtcNow;

        if (_lastSent.TryGetValue(dedupKey, out var last) && (now - last) < DedupWindow)
            return;

        _lastSent[dedupKey] = now;

        var parts = new List<string>
        {
            $"🚨 BarResPos — {safeSource}",
            $"🖥 Servidor: {Environment.MachineName}",
            $"🕒 Hora: {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
        };

        if (!string.IsNullOrWhiteSpace(user))
            parts.Add($"👤 Usuario: {Truncate(user, 100)}");

        parts.Add($"❌ Error: {safeMessage}");

        if (!string.IsNullOrWhiteSpace(details))
            parts.Add($"📋 Detalle:\n{Truncate(details, 1400)}");

        var text = Truncate(string.Join("\n\n", parts), 3900);

        try
        {
            var url = $"https://api.telegram.org/bot{_botToken}/sendMessage";
            await _httpClient.PostAsJsonAsync(url, new
            {
                chat_id = _chatId,
                text,
                disable_web_page_preview = true
            });
        }
        catch
        {
            // Sin internet o timeout: nunca interrumpir el POS local
        }
    }

    private static string Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLen ? value : value[..maxLen];
    }
}
