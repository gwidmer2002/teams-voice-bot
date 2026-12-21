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
    private static readonly (string[] Keywords, string Response)[] Rules =
    [
        (["alarme", "alarmes"], "J'ai compris que tu veux la liste des alarmes."),
        (["trunk", "trunks"], "J'ai compris que tu veux le statut des trunks."),
        (["historique", "log", "logs"], "J'ai compris que tu veux voir l'historique de tes appels."),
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

        foreach (var (keywords, response) in Rules)
        {
            var match = keywords.FirstOrDefault(keyword => tokens.Contains(keyword));
            if (match != null)
            {
                _logger.LogInformation("Mot-clé détecté : {Keyword} -> {Response}", match, response);
                return Task.FromResult<string?>(response);
            }
        }

        _logger.LogInformation("Aucun mot-clé reconnu dans : {Text}", userText);
        return Task.FromResult<string?>(FallbackResponse);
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
