using Microsoft.Extensions.Logging.Abstractions;
using TeamsVoiceBot.Media;

namespace TeamsVoiceBot.Tests;

public sealed class KeywordConversationServiceTests
{
    private static Task<string?> Respond(string text)
    {
        var service = new KeywordConversationService(NullLogger.Instance);
        return service.RespondAsync(text);
    }

    [Theory]
    [InlineData("alarmes")]
    [InlineData("Quelles sont les ALARMES actives ?")]
    [InlineData("donne-moi la liste des alarmééés")]
    public async Task Alarmes_ReturnsAlarmAcknowledgment(string text)
    {
        var response = await Respond(text);

        Assert.Contains("alarmes", response);
    }

    [Theory]
    [InlineData("trunk")]
    [InlineData("quel est le statut des trunks ?")]
    [InlineData("TRUNKS")]
    public async Task Trunks_ReturnsTrunkAcknowledgment(string text)
    {
        var response = await Respond(text);

        Assert.Contains("trunks", response);
    }

    [Theory]
    [InlineData("historique")]
    [InlineData("montre-moi les logs")]
    [InlineData("l'historique de mes appels")]
    public async Task Historique_ReturnsHistoryAcknowledgment(string text)
    {
        var response = await Respond(text);

        Assert.Contains("historique", response);
    }

    [Theory]
    [InlineData("bonjour")]
    [InlineData("")]
    [InlineData("le logiciel fonctionne")]
    public async Task Unknown_ReturnsFallback(string text)
    {
        var response = await Respond(text);

        Assert.Contains("Je n'ai pas compris", response);
    }

    [Fact]
    public async Task Priority_AlarmWins_WhenSeveralKeywordsPresent()
    {
        var response = await Respond("trunks et alarmes et logs");

        Assert.Contains("alarmes", response);
    }
}
