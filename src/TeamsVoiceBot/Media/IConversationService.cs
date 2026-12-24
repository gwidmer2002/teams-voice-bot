namespace TeamsVoiceBot.Media;

/// <summary>
/// Génère la réponse textuelle du bot à partir de ce que le participant vient de dire.
/// </summary>
public interface IConversationService
{
    /// <summary>
    /// Retourne le texte à prononcer, ou null pour ne rien dire.
    /// </summary>
    /// <param name="userText">Phrase reconnue.</param>
    /// <param name="languageCode">Langue de la conversation ("fr" ou "en").</param>
    /// <param name="cancellationToken">Jeton d'annulation.</param>
    Task<string?> RespondAsync(string userText, string languageCode, CancellationToken cancellationToken = default);
}
