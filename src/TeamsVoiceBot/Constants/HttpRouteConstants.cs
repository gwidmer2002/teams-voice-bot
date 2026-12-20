namespace TeamsVoiceBot.Constants;

/// <summary>
/// Routes HTTP exposées par le bot.
/// </summary>
public static class HttpRouteConstants
{
    /// <summary>Préfixe des notifications envoyées par le service de signalisation Graph/Teams.</summary>
    public const string CallSignalingRoutePrefix = "api/calling";

    /// <summary>Route des appels entrants (webhook "calling" du bot).</summary>
    public const string OnIncomingRequestRoute = "";

    /// <summary>Route des notifications d'appel (URL de notification du client).</summary>
    public const string OnNotificationRequestRoute = "notification";
}
