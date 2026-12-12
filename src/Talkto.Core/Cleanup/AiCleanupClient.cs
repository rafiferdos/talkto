using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Talkto.Core.Cleanup;

public sealed record AiCleanupOptions(string BaseUrl, string Model, string ApiKey, string Prompt, TimeSpan Timeout);

/// <summary>Text is always usable: on any failure it is the original, and Error says why.</summary>
public sealed record AiCleanupResult(string Text, string? Error);

/// <summary>Optional cleanup through any OpenAI-compatible /chat/completions endpoint.</summary>
public sealed class AiCleanupClient(HttpClient http)
{
    public async Task<AiCleanupResult> CleanAsync(AiCleanupOptions o, string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(text, null);
        if (string.IsNullOrWhiteSpace(o.BaseUrl) || string.IsNullOrWhiteSpace(o.Model))
            return new(text, "AI cleanup is on but the API address or model is not set.");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(o.Timeout);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, o.BaseUrl.TrimEnd('/') + "/chat/completions")
            { Content = new StringContent(Body(o, text), Encoding.UTF8, "application/json") };
            if (!string.IsNullOrWhiteSpace(o.ApiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.ApiKey);

            using var resp = await http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return new(text, $"AI cleanup failed (HTTP {(int)resp.StatusCode}).");

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            var content = doc.RootElement.TryGetProperty("choices", out var ch) && ch.ValueKind == JsonValueKind.Array && ch.GetArrayLength() > 0
                && ch[0].TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()?.Trim() : null;
            return string.IsNullOrEmpty(content) ? new(text, "AI cleanup returned an empty reply.") : new(content, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(text, "AI cleanup timed out."); }
        // Any other failure (bad header value, unsupported URL scheme...) must not lose the dictation either.
        catch (Exception e) when (e is not OperationCanceledException)
        { return new(text, "AI cleanup failed: " + e.Message); }
    }

    private static string Body(AiCleanupOptions o, string text)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("model", o.Model);
            w.WriteNumber("temperature", 0);
            w.WriteStartArray("messages");
            w.WriteStartObject(); w.WriteString("role", "system"); w.WriteString("content", o.Prompt); w.WriteEndObject();
            w.WriteStartObject(); w.WriteString("role", "user"); w.WriteString("content", text); w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
