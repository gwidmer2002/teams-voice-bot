namespace TeamsVoiceBot.Media;

/// <summary>
/// Mode SpeechEcho : le bot répète mot pour mot ce qu'il a reconnu.
/// </summary>
public sealed class EchoConversationService : IConversationService
{
    public Task<string?> RespondAsync(string userText, string languageCode, CancellationToken cancellationToken = default)
    {
        return Task.FromResult<string?>(userText);
    }
}
