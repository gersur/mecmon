using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Mecmon.Notify;

public static class WebhookNotificationSender
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task SendAsync(string url, NotificationContent content, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentNullException.ThrowIfNull(content);

        var json = JsonSerializer.Serialize(
            content.WebhookPayload,
            NotificationJsonContext.Default.WebhookPayload);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Webhook returned HTTP {(int)response.StatusCode}."));
        }
    }
}
