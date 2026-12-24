using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TeamsVoiceBot.Media.Speech;

namespace TeamsVoiceBot.Media;

/// <summary>
/// Mode Assistant : envoie la phrase reconnue à un point de terminaison « Chat Completions »
/// compatible OpenAI (OpenAI, Azure OpenAI v1, Azure AI Foundry, Mistral, Groq, Ollama, etc.)
/// et retourne la réponse de l'assistant. Un historique court est conservé par instance
/// (une instance par appel).
/// </summary>
public sealed class OpenAiConversationService : IConversationService
{
    private readonly HttpClient _httpClient;
    private readonly AppSettings _settings;
    private readonly ILogger _logger;
    private readonly List<ChatMessage> _history = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OpenAiConversationService(HttpClient httpClient, AppSettings settings, ILogger logger)
    {
        _httpClient = httpClient;
        _settings = settings;
        _logger = logger;
    }

    public async Task<string?> RespondAsync(string userText, string languageCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userText))
        {
            return null;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var userMessage = new ChatMessage("user", userText.Trim());
            var messages = new List<ChatMessage>();
            if (!string.IsNullOrWhiteSpace(_settings.LlmSystemPrompt))
            {
                messages.Add(new ChatMessage("system", _settings.LlmSystemPrompt));
            }

            if (LanguageSelection.Normalize(languageCode) == "en")
            {
                messages.Add(new ChatMessage("system", "Always answer in English."));
            }

            messages.AddRange(_history);
            messages.Add(userMessage);

            var payload = new Dictionary<string, object?>
            {
                ["model"] = _settings.LlmModel,
                ["messages"] = messages,
                ["max_tokens"] = _settings.LlmMaxTokens,
                ["temperature"] = 0.6,
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, _settings.LlmEndpoint);
            ApplyApiKey(request);

            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_settings.LlmTimeoutSeconds));

            try
            {
                using var response = await _httpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError(
                        "Le LLM a répondu HTTP {StatusCode} : {Body}",
                        (int)response.StatusCode,
                        Truncate(body, 500));
                    return null;
                }

                var reply = ExtractReply(body);
                if (string.IsNullOrWhiteSpace(reply))
                {
                    _logger.LogWarning("Réponse du LLM vide ou non exploitable : {Body}", Truncate(body, 500));
                    return null;
                }

                reply = reply.Trim();
                _history.Add(userMessage);
                _history.Add(new ChatMessage("assistant", reply));
                TrimHistory();
                return reply;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError("Délai dépassé ({Timeout} s) en attendant la réponse du LLM.", _settings.LlmTimeoutSeconds);
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur lors de l'appel au point de terminaison LLM.");
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ApplyApiKey(HttpRequestMessage request)
    {
        var headerName = string.IsNullOrWhiteSpace(_settings.LlmApiKeyHeader) ? "Authorization" : _settings.LlmApiKeyHeader!.Trim();
        var apiKey = _settings.LlmApiKey ?? string.Empty;

        if (string.Equals(headerName, "Authorization", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        else
        {
            request.Headers.TryAddWithoutValidation(headerName, apiKey);
        }
    }

    private static string? ExtractReply(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (!root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return null;
            }

            var firstChoice = choices[0];
            if (!firstChoice.TryGetProperty("message", out var message) ||
                !message.TryGetProperty("content", out var content) ||
                content.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return content.GetString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void TrimHistory()
    {
        var maxMessages = Math.Max(0, _settings.LlmHistoryTurns) * 2;
        while (_history.Count > maxMessages)
        {
            _history.RemoveAt(0);
        }
    }

    private static string Truncate(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : value[..maxLength] + "…";
    }

    private sealed record ChatMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);
}
