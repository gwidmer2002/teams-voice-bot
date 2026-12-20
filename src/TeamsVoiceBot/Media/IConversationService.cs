namespace TeamsVoiceBot.Media;

/// <summary>
/// Génère la réponse textuelle du bot à partir de ce que le participant vient de dire.
/// </summary>
public interface IConversationService
{
    /// <summary>Retourne le texte à prononcer, ou null pour ne rien dire.</summary>
    Task<string?> RespondAsync(string userText, CancellationToken cancellationToken = default);
}
