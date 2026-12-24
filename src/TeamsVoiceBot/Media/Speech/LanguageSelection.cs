namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Détection du choix de langue exprimé au premier prompt (« français », « French », « English »,
/// « anglais »...) et normalisation des codes de langue utilisés par les moteurs vocaux.
/// </summary>
public static class LanguageSelection
{
    // Racines acceptées (les deux langues de reconnaissance peuvent produire des variantes proches).
    private static readonly string[] FrenchPatterns = ["franc*", "french*"];
    private static readonly string[] EnglishPatterns = ["english*", "glish*", "angl*", "englich*", "inglich*", "engle*"];

    /// <summary>Code de langue interne : "en" si le code commence par "en", sinon "fr" (langue par défaut).</summary>
    public static string Normalize(string? languageCode)
    {
        return !string.IsNullOrWhiteSpace(languageCode) &&
               languageCode.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase)
            ? "en"
            : "fr";
    }

    /// <summary>Code BCP-47 utilisé par Azure AI Speech pour la langue donnée.</summary>
    public static string ToAzureLanguage(string languageCode)
    {
        return Normalize(languageCode) == "en" ? "en-US" : "fr-FR";
    }

    /// <summary>
    /// Détecte si la phrase exprime un choix de langue. Retourne true et le code ("fr" ou "en").
    /// La correspondance porte sur des mots entiers (racines), sans casse ni accents.
    /// </summary>
    public static bool TryDetect(string? text, out string languageCode)
    {
        languageCode = string.Empty;
        var tokens = KeywordConversationService.Tokenize(text ?? string.Empty);
        if (tokens.Count == 0)
        {
            return false;
        }

        if (tokens.Any(token => FrenchPatterns.Any(pattern => Matches(token, pattern))))
        {
            languageCode = "fr";
            return true;
        }

        if (tokens.Any(token => EnglishPatterns.Any(pattern => Matches(token, pattern))))
        {
            languageCode = "en";
            return true;
        }

        return false;
    }

    internal static bool Matches(string token, string pattern)
    {
        return pattern.EndsWith('*')
            ? token.StartsWith(pattern[..^1], StringComparison.Ordinal)
            : string.Equals(token, pattern, StringComparison.Ordinal);
    }
}
