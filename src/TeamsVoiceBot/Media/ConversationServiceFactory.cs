using TeamsVoiceBot.Constants;

namespace TeamsVoiceBot.Media;

/// <summary>
/// Crée un service de conversation par appel (l'historique du LLM reste ainsi isolé entre appels).
/// </summary>
public sealed class ConversationServiceFactory
{
    private readonly AppSettings _settings;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILoggerFactory _loggerFactory;

    public ConversationServiceFactory(AppSettings settings, IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory)
    {
        _settings = settings;
        _httpClientFactory = httpClientFactory;
        _loggerFactory = loggerFactory;
    }

    /// <summary>Crée le service de conversation adapté au mode configuré.</summary>
    public IConversationService Create()
    {
        if (_settings.Mode == BotMode.Keywords)
        {
            return new KeywordConversationService(_loggerFactory.CreateLogger<KeywordConversationService>());
        }

        if (_settings.Mode == BotMode.Assistant)
        {
            var httpClient = _httpClientFactory.CreateClient(AppConstants.LlmHttpClientName);
            return new OpenAiConversationService(httpClient, _settings, _loggerFactory.CreateLogger<OpenAiConversationService>());
        }

        return new EchoConversationService();
    }
}
