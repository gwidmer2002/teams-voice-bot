using System.Globalization;
using System.Text;
using TeamsVoiceBot.Media.Speech;

namespace TeamsVoiceBot.Media;

/// <summary>
/// Mode Keywords : détecte des mots-clés dans la phrase reconnue et répond une confirmation
/// d'intention, en français ou en anglais selon la langue choisie au premier prompt.
/// La correspondance porte sur des racines de mots, sans tenir compte des accents ni de la casse.
/// </summary>
public sealed class KeywordConversationService : IConversationService
{
    private static readonly (string[] Patterns, string Response)[] FrenchRules =
    [
        (["alarm*"], "J'ai compris que tu veux la liste des alarmes."),
        (["trunk*", "tronc*"], "J'ai compris que tu veux le statut des trunks."),
        (["histor*", "log", "logs"], "J'ai compris que tu veux voir l'historique de tes appels."),
    ];

    private static readonly (string[] Patterns, string Response)[] EnglishRules =
    [
        (["alarm*"], "I understand you want the list of alarms."),
        (["trunk*"], "I understand you want the trunk status."),
        (["histor*", "log", "logs"], "I understand you want to see your call history."),
    ];

    private const string FrenchFallback = "Je n'ai pas compris. Tu peux dire : alarmes, trunks, ou historique.";
    private const string EnglishFallback = "I didn't understand. You can say: alarms, trunks, or history.";

    private readonly ILogger _logger;

    public KeywordConversationService(ILogger logger)
    {
        _logger = logger;
    }

    public Task<string?> RespondAsync(string userText, string languageCode, CancellationToken cancellationToken = default)
    {
        var english = LanguageSelection.Normalize(languageCode) == "en";
        var rules = english ? EnglishRules : FrenchRules;
        var tokens = Tokenize(userText ?? string.Empty);

        foreach (var (patterns, response) in rules)
        {
            var match = patterns.FirstOrDefault(pattern => tokens.Any(token => LanguageSelection.Matches(token, pattern)));
            if (match != null)
            {
                _logger.LogInformation("Mot-clé détecté ({Language}) : {Keyword} -> {Response}", english ? "en" : "fr", match, response);
                return Task.FromResult<string?>(response);
            }
        }

        _logger.LogInformation("Aucun mot-clé reconnu ({Language}) dans : {Text}", english ? "en" : "fr", userText);
        return Task.FromResult<string?>(english ? EnglishFallback : FrenchFallback);
    }

    /// <summary>Découpe le texte en mots minuscules sans accents (ex. « Alarmes ! » -> alarmes).</summary>
    internal static HashSet<string> Tokenize(string text)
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
