namespace TeamsVoiceBot.Constants;

/// <summary>
/// Constantes globales de l'application.
/// </summary>
public static class AppConstants
{
    /// <summary>Nom logique du bot (utilisé par le SDK Graph Communications).</summary>
    public const string BotName = "TeamsVoiceBot";

    /// <summary>Nom du service Windows.</summary>
    public const string WindowsServiceName = "TeamsVoiceBot";

    /// <summary>Point d'entrée Graph utilisé pour créer/joindre les appels.</summary>
    public const string PlaceCallEndpointUrl = "https://graph.microsoft.com/v1.0";

    /// <summary>Ressource Microsoft Graph pour l'acquisition des jetons OAuth.</summary>
    public const string GraphResource = "https://graph.microsoft.com";

    /// <summary>Nom du client HTTP nommé utilisé pour appeler le LLM.</summary>
    public const string LlmHttpClientName = "llm";
}
