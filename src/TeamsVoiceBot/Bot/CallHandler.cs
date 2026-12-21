using System.Timers;
using Microsoft.Graph.Communications.Calls;
using Microsoft.Graph.Communications.Calls.Media;
using Microsoft.Graph.Communications.Common;
using Microsoft.Graph.Communications.Resources;
using Microsoft.Graph.Models;
using TeamsVoiceBot.Media;
using TeamsVoiceBot.Media.Speech;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Bot;

/// <summary>
/// Gestionnaire d'un appel : maintient l'appel en vie, suit les participants et possède le flux média.
/// </summary>
public sealed class CallHandler : HeartbeatHandler
{
    private readonly ILogger _logger;

    /// <summary>Appel Graph Communications associé.</summary>
    public ICall Call { get; }

    /// <summary>Flux média de l'appel.</summary>
    public BotMediaStream BotMediaStream { get; }

    public CallHandler(
        ICall statefulCall,
        AppSettings settings,
        ILogger logger,
        ConversationServiceFactory conversationFactory,
        SpeechEngineFactory speechEngineFactory)
        : base(TimeSpan.FromMinutes(10), statefulCall?.GraphLogger)
    {
        Call = statefulCall ?? throw new ArgumentNullException(nameof(statefulCall));
        _logger = logger;

        Call.OnUpdated += CallOnUpdated;
        Call.Participants.OnUpdated += ParticipantsOnUpdated;

        var mediaSession = Call.GetLocalMediaSession()
            ?? throw new InvalidOperationException($"Aucune session média locale n'est associée à l'appel {Call.Id}.");

        BotMediaStream = new BotMediaStream(mediaSession, settings, GraphLogger, logger, conversationFactory, speechEngineFactory);
    }

    /// <inheritdoc />
    protected override Task HeartbeatAsync(ElapsedEventArgs args)
    {
        // Maintient l'appel actif auprès du service (toutes les 10 minutes).
        return Call.KeepAliveAsync();
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Call.OnUpdated -= CallOnUpdated;
            Call.Participants.OnUpdated -= ParticipantsOnUpdated;
            _ = BotMediaStream.ShutdownAsync().ForgetAndLogExceptionAsync(GraphLogger, "Arrêt du flux média");
        }

        base.Dispose(disposing);
    }

    private void CallOnUpdated(ICall sender, ResourceEventArgs<Call> e)
    {
        _logger.LogInformation(
            "Appel {CallId} : état {OldState} -> {NewState} ({Message})",
            sender.Id,
            e.OldResource.State,
            e.NewResource.State,
            e.NewResource.ResultInfo?.Message);

        if (e.OldResource.State != e.NewResource.State && e.NewResource.State == CallState.Established)
        {
            _logger.LogInformation("Appel {CallId} établi : le bot est dans la réunion.", sender.Id);
        }

        if (e.OldResource.State == CallState.Established && e.NewResource.State == CallState.Terminated)
        {
            _logger.LogInformation("Appel {CallId} terminé : arrêt du flux média.", sender.Id);
            _ = BotMediaStream.ShutdownAsync().ForgetAndLogExceptionAsync(GraphLogger, "Arrêt du flux média (appel terminé)");
        }
    }

    private void ParticipantsOnUpdated(IParticipantCollection sender, CollectionEventArgs<IParticipant> args)
    {
        try
        {
            foreach (var participant in args.AddedResources)
            {
                if (!BotMediaStream.Participants.Contains(participant))
                {
                    BotMediaStream.Participants.Add(participant);
                }
            }

            foreach (var participant in args.RemovedResources)
            {
                BotMediaStream.Participants.Remove(participant);
            }

            _logger.LogDebug("Participants de l'appel {CallId} : {Count}.", Call.Id, BotMediaStream.Participants.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erreur lors de la mise à jour des participants de l'appel {CallId}.", Call.Id);
        }
    }
}
