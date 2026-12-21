using System.Globalization;
using System.Text;

namespace TeamsVoiceBot.Media;

/// <summary>
/// Mode Keywords : détecte des mots-clés dans la phrase reconnue et répond une confirmation
/// d'intention (en attendant le branchement aux données réelles du SBC).
/// La correspondance porte sur les mots complets, sans tenir compte des accents ni de la casse.
/// </summary>
public sealed class KeywordConversationService : IConversationService
{
    /// <summary>
    /// Règles de détection, dans l'ordre de priorité. Un motif terminé par « * » correspond
    /// à toute forme commençant par la racine (alarm* -> alarme, alarmes, alarmé...), sinon le mot
    /// doit être exact (log, logs). La détection porte sur chaque mot de la phrase, sans accents.
    /// </summary>
    private static readonly (string[] Patterns, string Response)[] Rules =
    [
        (["alarm*"], "J'ai compris que tu veux la liste des alarmes."),
        (["trunk*", "tronc*"], "J'ai compris que tu veux le statut des trunks."),
        (["histor*", "log", "logs"], "J'ai compris que tu veux voir l'historique de tes appels."),
    ];

    private const string FallbackResponse = "Je n'ai pas compris. Tu peux dire : alarmes, trunks, ou historique.";

    private readonly ILogger _logger;

    public KeywordConversationService(ILogger logger)
    {
        _logger = logger;
    }

    public Task<string?> RespondAsync(string userText, CancellationToken cancellationToken = default)
    {
        var tokens = Tokenize(userText ?? string.Empty);

        foreach (var (patterns, response) in Rules)
        {
            var match = patterns.FirstOrDefault(pattern => tokens.Any(token => TokenMatches(token, pattern)));
            if (match != null)
            {
                _logger.LogInformation("Mot-clé détecté : {Keyword} -> {Response}", match, response);
                return Task.FromResult<string?>(response);
            }
        }

        _logger.LogInformation("Aucun mot-clé reconnu dans : {Text}", userText);
        return Task.FromResult<string?>(FallbackResponse);
    }

    /// <summary>Un motif « racine* » correspond au préfixe ; sinon le mot doit être identique.</summary>
    private static bool TokenMatches(string token, string pattern)
    {
        return pattern.EndsWith('*')
            ? token.StartsWith(pattern[..^1], StringComparison.Ordinal)
            : string.Equals(token, pattern, StringComparison.Ordinal);
    }

    /// <summary>Découpe le texte en mots minuscules sans accents (ex. « Alarmes ! » -> alarmes).</summary>
    private static HashSet<string> Tokenize(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        return builder
            .ToString()
            .Split([' ', '\'', '’', '.', ',', '!', '?', ';', ':', '-', '_', '"', '«', '»', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
    }
}
