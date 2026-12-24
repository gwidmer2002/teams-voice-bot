using TeamsVoiceBot.Media.Speech;

namespace TeamsVoiceBot.Tests;

public sealed class LanguageSelectionTests
{
    [Theory]
    [InlineData("français")]
    [InlineData("Français !")]
    [InlineData("francais")]
    [InlineData("je veux continuer en français")]
    [InlineData("French")]
    [InlineData("I want to speak French")]
    public void TryDetect_FrenchChoice_ReturnsFr(string text)
    {
        Assert.True(LanguageSelection.TryDetect(text, out var language));
        Assert.Equal("fr", language);
    }

    [Theory]
    [InlineData("English")]
    [InlineData("english please")]
    [InlineData("anglais")]
    [InlineData("en anglais s'il te plaît")]
    [InlineData("anglèche")] // transcription fréquente de « English » par le modèle français
    [InlineData("I want to speak English")]
    public void TryDetect_EnglishChoice_ReturnsEn(string text)
    {
        Assert.True(LanguageSelection.TryDetect(text, out var language));
        Assert.Equal("en", language);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bonjour")]
    [InlineData("quelles sont les alarmes")]
    [InlineData("show me the trunks")]
    [InlineData("42")]
    public void TryDetect_OtherUtterance_ReturnsFalse(string text)
    {
        Assert.False(LanguageSelection.TryDetect(text, out _));
    }

    [Theory]
    [InlineData("fr-FR", "fr")]
    [InlineData("FR", "fr")]
    [InlineData(null, "fr")]
    [InlineData("en-US", "en")]
    [InlineData("EN", "en")]
    [InlineData("en-GB", "en")]
    public void Normalize_MapsToInternalLanguageCode(string? input, string expected)
    {
        Assert.Equal(expected, LanguageSelection.Normalize(input));
    }

    [Theory]
    [InlineData("fr", "fr-FR")]
    [InlineData("en", "en-US")]
    public void ToAzureLanguage_ReturnsBcp47Code(string input, string expected)
    {
        Assert.Equal(expected, LanguageSelection.ToAzureLanguage(input));
    }
}
