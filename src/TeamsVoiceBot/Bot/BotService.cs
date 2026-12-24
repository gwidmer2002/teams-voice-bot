using System.Collections.Concurrent;
using System.Net;
using Microsoft.Graph.Communications.Calls;
using Microsoft.Graph.Communications.Calls.Media;
using Microsoft.Graph.Communications.Client;
using Microsoft.Graph.Communications.Client.Authentication;
using Microsoft.Graph.Communications.Common;
using Microsoft.Graph.Communications.Common.Telemetry;
using Microsoft.Graph.Communications.Resources;
using Microsoft.Graph.Contracts;
using Microsoft.Graph.Models;
using Microsoft.Identity.Client;
using Microsoft.Skype.Bots.Media;
using TeamsVoiceBot.Constants;
using TeamsVoiceBot.Media;
using TeamsVoiceBot.Media.Speech;
using TeamsVoiceBot.Models;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Bot;

/// <summary>
/// Service central : construit le client Graph Communications (authentification MSAL +
/// Real-time Media Platform), gère les appels entrants, la participation aux réunions et l'arrêt.
/// </summary>
public sealed class BotService : IBotService, IDisposable
{
    private const string PendingCallId = "";

    private readonly IGraphLogger _graphLogger;
    private readonly ILogger<BotService> _logger;
    private readonly AppSettings _settings;
    private readonly IBotMediaLogger _mediaPlatformLogger;
    private readonly ConversationServiceFactory _conversationFactory;
    private readonly SpeechEngineFactory _speechEngineFactory;

    /// <summary>Réunions réservées : clé de réunion -> identifiant d'appel (évite les doubles participations).</summary>
    private readonly ConcurrentDictionary<string, string> _meetingCallIds = new();

    private int _shutdown;
    private int _disposed;

    /// <inheritdoc />
    public ConcurrentDictionary<string, CallHandler> CallHandlers { get; } = new();

    /// <inheritdoc />
    public ICommunicationsClient Client { get; private set; } = null!;

    public BotService(
        IGraphLogger graphLogger,
        ILogger<BotService> logger,
        AppSettings settings,
        IBotMediaLogger mediaLogger,
        ConversationServiceFactory conversationFactory,
        SpeechEngineFactory speechEngineFactory)
    {
        _graphLogger = graphLogger;
        _logger = logger;
        _settings = settings;
        _mediaPlatformLogger = mediaLogger;
        _conversationFactory = conversationFactory;
        _speechEngineFactory = speechEngineFactory;
    }

    /// <inheritdoc />
    public void Initialize()
    {
        _logger.LogInformation(
            "Initialisation du bot v{Version} : mode={Mode}, cloud={Cloud}, langues={Language}, devLocal={LocalDev}.",
            Constants.AppInfo.Version,
            _settings.Mode,
            _settings.Cloud,
            _settings.BotLanguage,
            _settings.UseLocalDevSettings);

        if (string.IsNullOrWhiteSpace(_settings.AdminApiKey))
        {
            _logger.LogWarning("AdminApiKey n'est pas configurée : les points de terminaison d'administration /api/calls sont ouverts à tous.");
        }

        var name = GetType().Assembly.GetName().Name ?? AppConstants.BotName;
        var builder = new CommunicationsClientBuilder(name, _settings.AadAppId, _graphLogger);

        // --- Authentification ---
        // Sortant : jeton OAuth Microsoft Graph obtenu via MSAL (cache de jetons intégré).
        // Entrant : validation intégrée du SDK (DefaultInboundRequestValidator, jetons Entra ID et OID legacy).
        var authorityTenant = string.IsNullOrWhiteSpace(_settings.AadTenantId) ? "common" : _settings.AadTenantId!.Trim();
        var msalApplication = ConfidentialClientApplicationBuilder
            .Create(_settings.AadAppId)
            .WithClientSecret(_settings.AadAppSecret)
            .WithAuthority($"https://login.microsoftonline.com/{authorityTenant}")
            .Build();

        var tokenProvider = new MsalTokenProvider(msalApplication, AppConstants.GraphResource);
        var outboundAuthenticator = new BearerTokenAuthenticator(tokenProvider, _graphLogger);
        var cloud = Enum.Parse<CommunicationsCloud>(_settings.Cloud.Trim(), ignoreCase: true);
        builder.SetAuthentication(outboundAuthenticator, cloud);

        // --- Real-time Media Platform ---
        var mediaPlatformSettings = new MediaPlatformSettings
        {
            ApplicationId = _settings.AadAppId,
            MediaPlatformLogger = _mediaPlatformLogger,
            MediaPlatformInstanceSettings = new MediaPlatformInstanceSettings
            {
                CertificateThumbprint = _settings.CertificateThumbprint!,
                InstanceInternalPort = _settings.MediaInternalPort,
                InstancePublicIPAddress = IPAddress.Any,
                InstancePublicPort = _settings.MediaInstanceExternalPort,
                ServiceFqdn = _settings.MediaDnsName!,
            },
        };

        var notificationUrl = new Uri(
            $"https://{_settings.ServiceDnsName}:{_settings.BotInstanceExternalPort}/{HttpRouteConstants.CallSignalingRoutePrefix}/{HttpRouteConstants.OnNotificationRequestRoute}");

        _logger.LogInformation("URL de notification : {NotificationUrl}", notificationUrl);
        _logger.LogInformation(
            "Média : {MediaDnsName}:{MediaExternalPort} -> UDP interne {MediaInternalPort} (certificat {Thumbprint}).",
            _settings.MediaDnsName,
            _settings.MediaInstanceExternalPort,
            _settings.MediaInternalPort,
            _settings.CertificateThumbprint);

        builder.SetNotificationUrl(notificationUrl);
        builder.SetMediaPlatformSettings(mediaPlatformSettings);
        builder.SetServiceBaseUrl(new Uri(AppConstants.PlaceCallEndpointUrl));

        Client = builder.Build();
        Client.Calls().OnIncoming += CallsOnIncoming;
        Client.Calls().OnUpdated += CallsOnUpdated;

        _logger.LogInformation("Client Graph Communications prêt.");

        // Préchauffe les moteurs vocaux (chargement du modèle Piper/Vosk) et pré-génère
        // le message d'accueil en arrière-plan : le décrochage suivant est immédiat.
        if (_settings.Mode != BotMode.Echo)
        {
            _ = Task.Run(() => SpeechService.PrewarmGreetingAsync(_settings, _speechEngineFactory, _logger));
        }
    }

    /// <inheritdoc />
    public async Task Shutdown()
    {
        if (Client == null || Interlocked.Exchange(ref _shutdown, 1) == 1)
        {
            return;
        }

        _logger.LogWarning("Arrêt du bot : terminaison des appels en cours...");
        try
        {
            await Client.TerminateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erreur lors de la terminaison des appels.");
        }

        foreach (var handler in CallHandlers.Values)
        {
            try
            {
                await handler.BotMediaStream.ShutdownAsync().ConfigureAwait(false);
                handler.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Erreur lors de la libération d'un gestionnaire d'appel.");
            }
        }

        CallHandlers.Clear();
        Dispose();
    }

    /// <inheritdoc />
    public async Task EndCallByThreadIdAsync(string callIdOrThreadId)
    {
        var handler = GetHandlerOrThrow(callIdOrThreadId);
        var callId = handler.Call.Id;

        try
        {
            await handler.Call.DeleteAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Suppression de l'appel {CallId} via Graph impossible : retrait forcé de l'état local.", callId);

            // Retire l'appel de l'état du SDK (déclenche OnUpdated avec la ressource dans RemovedResources).
            if (!string.IsNullOrEmpty(callId))
            {
                Client.Calls().TryForceRemove(callId, out _);
            }
        }
    }

    /// <inheritdoc />
    public async Task<ICall> JoinCallAsync(JoinCallBody joinCallBody)
    {
        if (joinCallBody == null)
        {
            throw new ArgumentNullException(nameof(joinCallBody));
        }

        // Identifiant de corrélation pour les journaux.
        var scenarioId = Guid.NewGuid();

        var (chatInfo, meetingInfo) = JoinInfo.ParseJoinUrl(joinCallBody.JoinUrl);

        // Une URL courte (/meet/<id>) ne contient pas l'organisateur : le tenant doit venir du corps de la requête.
        var tenantId = (meetingInfo as OrganizerMeetingInfo)?.Organizer?.GetPrimaryIdentity()?.GetTenantId()
            ?? joinCallBody.TenantId;

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw new ArgumentException(
                "TenantId est obligatoire pour rejoindre une réunion via une URL courte (/meet/<id>), car l'URL ne contient pas l'organisateur.",
                nameof(joinCallBody));
        }

        var meetingKey = GetMeetingKey(chatInfo, meetingInfo, tenantId);

        if (!TryReserveMeeting(meetingKey))
        {
            throw new MeetingAlreadyJoinedException("Le bot participe déjà à cette réunion.");
        }

        try
        {
            var mediaSession = CreateLocalMediaSession();

            var joinParams = new JoinMeetingParameters(chatInfo, meetingInfo, mediaSession)
            {
                TenantId = tenantId,
            };

            if (!string.IsNullOrWhiteSpace(joinCallBody.DisplayName))
            {
                // Si un nom affiché est fourni, le bot rejoint en invité anonyme avec ce nom.
                // Il peut alors être placé dans le lobby tant que l'accès n'est pas autorisé.
                joinParams.GuestIdentity = new Identity
                {
                    Id = Guid.NewGuid().ToString(),
                    DisplayName = joinCallBody.DisplayName,
                };
            }

            var statefulCall = await Client.Calls().AddAsync(joinParams, scenarioId).ConfigureAwait(false);

            _meetingCallIds.TryUpdate(meetingKey, statefulCall.Id, PendingCallId);
            statefulCall.GraphLogger.Info($"Appel créé : {statefulCall.Id}");
            _logger.LogInformation("Participation demandée : callId={CallId}, threadId={ThreadId}", statefulCall.Id, chatInfo?.ThreadId);
            return statefulCall;
        }
        catch
        {
            _meetingCallIds.TryRemove(new KeyValuePair<string, string>(meetingKey, PendingCallId));
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        Client?.Dispose();
    }

    private static string GetMeetingKey(ChatInfo? chatInfo, MeetingInfo meetingInfo, string tenantId)
    {
        if (meetingInfo is JoinMeetingIdMeetingInfo joinMeetingIdMeetingInfo)
        {
            return $"joinMeetingId:{tenantId.ToLowerInvariant()}:{joinMeetingIdMeetingInfo.JoinMeetingId}";
        }

        return $"thread:{chatInfo?.ThreadId}";
    }

    private bool TryReserveMeeting(string meetingKey)
    {
        while (!_meetingCallIds.TryAdd(meetingKey, PendingCallId))
        {
            if (!_meetingCallIds.TryGetValue(meetingKey, out var existingCallId))
            {
                continue;
            }

            if (existingCallId == PendingCallId || Client.Calls()[existingCallId] != null)
            {
                return false;
            }

            // La réservation pointe vers un appel qui n'existe plus : elle est obsolète.
            if (_meetingCallIds.TryUpdate(meetingKey, PendingCallId, existingCallId))
            {
                return true;
            }
        }

        return true;
    }

    /// <summary>
    /// Enregistre le thread de conversation comme réservation de l'appel (une URL courte ne connaît
    /// son thread qu'après la participation). Si un autre appel actif détient déjà ce thread, c'est un doublon.
    /// </summary>
    private void ReserveMeetingThread(ICall call)
    {
        var threadId = call.Resource?.ChatInfo?.ThreadId;
        if (string.IsNullOrEmpty(threadId))
        {
            return;
        }

        var threadKey = $"thread:{threadId}";
        while (true)
        {
            var existingCallId = _meetingCallIds.GetOrAdd(threadKey, call.Id);
            if (existingCallId == call.Id)
            {
                return;
            }

            if (existingCallId != PendingCallId && Client.Calls()[existingCallId] != null)
            {
                _logger.LogWarning(
                    "L'appel {CallId} est dans le thread {ThreadId} déjà rejoint par l'appel {ExistingCallId} : fin de l'appel en double.",
                    call.Id,
                    threadId,
                    existingCallId);
                _ = call.DeleteAsync().ForgetAndLogExceptionAsync(call.GraphLogger, $"Fin de l'appel en double {call.Id}");
                return;
            }

            if (_meetingCallIds.TryUpdate(threadKey, call.Id, existingCallId))
            {
                return;
            }
        }
    }

    private void CallOnUpdated(ICall sender, ResourceEventArgs<Call> args)
    {
        ReserveMeetingThread(sender);
    }

    /// <summary>Crée la session média locale (audio seul, bidirectionnel, PCM 16 kHz).</summary>
    private ILocalMediaSession CreateLocalMediaSession(Guid mediaSessionId = default)
    {
        return Client.CreateMediaSession(
            new AudioSocketSettings
            {
                StreamDirections = StreamDirection.Sendrecv,
                SupportedAudioFormat = AudioFormat.Pcm16K,
                ReceiveUnmixedMeetingAudio = false,
            },
            new VideoSocketSettings
            {
                StreamDirections = StreamDirection.Inactive,
            },
            mediaSessionId: mediaSessionId);
    }

    /// <summary>Répond aux appels entrants (bot appelé directement dans Teams).</summary>
    private void CallsOnIncoming(ICallCollection sender, CollectionEventArgs<ICall> args)
    {
        foreach (var call in args.AddedResources)
        {
            var mediaSession = Guid.TryParse(call.Id, out var callId)
                ? CreateLocalMediaSession(callId)
                : CreateLocalMediaSession();

            _ = call.AnswerAsync(mediaSession).ForgetAndLogExceptionAsync(
                call.GraphLogger,
                $"Réponse à l'appel entrant {call.Id}");
        }
    }

    private void CallsOnUpdated(ICallCollection sender, CollectionEventArgs<ICall> args)
    {
        foreach (var call in args.AddedResources)
        {
            try
            {
                var callHandler = new CallHandler(call, _settings, _logger, _conversationFactory, _speechEngineFactory);
                CallHandlers[call.Id] = callHandler;
                call.OnUpdated += CallOnUpdated;
                ReserveMeetingThread(call);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Impossible de créer le gestionnaire de l'appel {CallId}.", call.Id);
            }
        }

        foreach (var call in args.RemovedResources)
        {
            call.OnUpdated -= CallOnUpdated;

            foreach (var meetingCall in _meetingCallIds.Where(entry => entry.Value == call.Id).ToList())
            {
                _meetingCallIds.TryRemove(meetingCall);
            }

            if (CallHandlers.TryRemove(call.Id, out var handler))
            {
                _logger.LogInformation("Appel {CallId} retiré : libération des ressources.", call.Id);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await handler.BotMediaStream.ShutdownAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Erreur lors de l'arrêt du flux média de l'appel {CallId}.", call.Id);
                    }
                    finally
                    {
                        handler.Dispose();
                    }
                });
            }
        }
    }

    private CallHandler GetHandlerOrThrow(string callIdOrThreadId)
    {
        if (CallHandlers.TryGetValue(callIdOrThreadId, out var handler))
        {
            return handler;
        }

        return CallHandlers.Values.FirstOrDefault(h => h.Call.Resource?.ChatInfo?.ThreadId == callIdOrThreadId)
            ?? throw new ArgumentException($"Aucun appel trouvé pour l'identifiant ou le thread '{callIdOrThreadId}'.", nameof(callIdOrThreadId));
    }
}
