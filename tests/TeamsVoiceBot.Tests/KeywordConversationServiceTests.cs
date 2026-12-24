using Microsoft.Extensions.Logging.Abstractions;
using TeamsVoiceBot.Media;

namespace TeamsVoiceBot.Tests;

public sealed class KeywordConversationServiceTests
{
    private static Task<string?> Respond(string text, string language = "fr")
    {
        var service = new KeywordConversationService(NullLogger.Instance);
        return service.RespondAsync(text, language);
    }

    [Theory]
    [InlineData("alarmes")]
    [InlineData("Quelles sont les ALARMES actives ?")]
    [InlineData("donne-moi la liste des alarmééés")]
    [InlineData("peux-tu me montrer les alarmes critiques du SBC")]
    [InlineData("il y a une alarme sur le trunk")]
    public async Task Alarmes_InFrench_ReturnsAlarmAcknowledgment(string text)
    {
        var response = await Respond(text, "fr");

        Assert.Equal("J'ai compris que tu veux la liste des alarmes.", response);
    }

    [Theory]
    [InlineData("trunk")]
    [InlineData("quel est le statut des trunks ?")]
    [InlineData("TRUNKS")]
    [InlineData("est-ce que le trunk principal est enregistré")]
    [InlineData("montre-moi l'état du tronc SIP")]
    public async Task Trunks_InFrench_ReturnsTrunkAcknowledgment(string text)
    {
        var response = await Respond(text, "fr");

        Assert.Contains("trunks", response);
    }

    [Theory]
    [InlineData("historique")]
    [InlineData("montre-moi les logs")]
    [InlineData("l'historique de mes appels")]
    [InlineData("je veux voir l'historique complet")]
    [InlineData("affiche les logs du bot")]
    public async Task Historique_InFrench_ReturnsHistoryAcknowledgment(string text)
    {
        var response = await Respond(text, "fr");

        Assert.Contains("historique", response);
    }

    [Theory]
    [InlineData("bonjour")]
    [InlineData("")]
    [InlineData("le logiciel fonctionne")]
    [InlineData("je voudrais un café")]
    public async Task Unknown_InFrench_ReturnsFrenchFallback(string text)
    {
        var response = await Respond(text, "fr");

        Assert.Contains("Je n'ai pas compris", response);
    }

    [Fact]
    public async Task Priority_AlarmWins_WhenSeveralKeywordsPresent()
    {
        var response = await Respond("trunks et alarmes et logs", "fr");

        Assert.Contains("alarmes", response);
    }

    [Theory]
    [InlineData("alarms")]
    [InlineData("Can you show me the active alarms on the SBC?")]
    [InlineData("ALARM list please")]
    public async Task Alarms_InEnglish_ReturnsEnglishAlarmAcknowledgment(string text)
    {
        var response = await Respond(text, "en");

        Assert.Equal("I understand you want the list of alarms.", response);
    }

    [Theory]
    [InlineData("trunk")]
    [InlineData("What is the status of the trunks?")]
    [InlineData("show me the trunk status")]
    public async Task Trunks_InEnglish_ReturnsEnglishTrunkAcknowledgment(string text)
    {
        var response = await Respond(text, "en");

        Assert.Contains("trunk status", response);
    }

    [Theory]
    [InlineData("history")]
    [InlineData("show me the call history")]
    [InlineData("logs")]
    [InlineData("I want to see the logs")]
    public async Task History_InEnglish_ReturnsEnglishHistoryAcknowledgment(string text)
    {
        var response = await Respond(text, "en");

        Assert.Contains("call history", response);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("")]
    [InlineData("the software works")]
    public async Task Unknown_InEnglish_ReturnsEnglishFallback(string text)
    {
        var response = await Respond(text, "en");

        Assert.Contains("I didn't understand", response);
    }

    [Fact]
    public async Task EnglishLanguageCode_IsDetectedFromRegionalCode()
    {
        var response = await Respond("show me the alarms", "en-US");

        Assert.Equal("I understand you want the list of alarms.", response);
    }
}
