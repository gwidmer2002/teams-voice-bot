using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Graph.Communications.Calls;
using Microsoft.Graph.Communications.Calls.Media;
using Microsoft.Graph.Communications.Common;
using Microsoft.Graph.Communications.Common.Telemetry;
using Microsoft.Skype.Bots.Media;
using TeamsVoiceBot.Media;
using TeamsVoiceBot.Media.Speech;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Bot;

/// <summary>
/// Flux média d'un appel : reçoit l'audio du socket média Teams et, selon le mode, le renvoie
/// tel quel (Echo) ou le traite via reconnaissance + conversation + synthèse (SpeechEcho / Assistant).
/// Tous les tampons à émettre passent par une file ordonnée unique vers le lecteur audio.
/// </summary>
public sealed class BotMediaStream : ObjectRootDisposable
{
    private readonly AppSettings _settings;
    private readonly ILogger _logger;
    private readonly IAudioSocket _audioSocket;
    private readonly AudioVideoFramePlayer? _player;
    private readonly SpeechService? _speechService;
    private readonly SemaphoreSlim _enqueueLock = new(1, 1);

    // File ordonnée : producteurs multiples (média entrant, synthèse), un seul consommateur (le lecteur).
    private readonly Channel<List<AudioMediaBuffer>> _pendingAudio =
        Channel.CreateUnbounded<List<AudioMediaBuffer>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _audioWriterTask;

    private int _shutdown;
    private int _greetingSent;

    /// <summary>Participants actuellement dans l'appel.</summary>
    public List<IParticipant> Participants { get; } = new();

    public BotMediaStream(
        ILocalMediaSession mediaSession,
        AppSettings settings,
        IGraphLogger graphLogger,
        ILogger logger,
        ConversationServiceFactory conversationFactory,
        SpeechEngineFactory speechEngineFactory)
        : base(graphLogger)
    {
        ArgumentNullException.ThrowIfNull(mediaSession);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(conversationFactory);
        ArgumentNullException.ThrowIfNull(speechEngineFactory);

        _settings = settings;
        _logger = logger;
        _audioSocket = mediaSession.AudioSocket
            ?? throw new InvalidOperationException("La session média ne contient pas de socket audio.");

        try
        {
            // Lecteur audio : envoie vers Teams des trames de 20 ms (PCM 16 kHz).
            // 300 ms de pré-tamponnage au lieu de 1000 : démarrage de la lecture plus rapide.
            _player = new AudioVideoFramePlayer(
                (AudioSocket)_audioSocket,
                null,
                new AudioVideoFramePlayerSettings(new AudioSettings(20), new VideoSettings(), 300));
            _logger.LogInformation("Lecteur audio créé pour l'appel.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Impossible de créer le lecteur audio : le bot ne pourra pas émettre de son.");
            _player = null;
        }

        _audioWriterTask = Task.Run(ConsumePendingAudioAsync);

        if (_settings.Mode != BotMode.Echo)
        {
            _speechService = new SpeechService(_settings, conversationFactory.Create(), speechEngineFactory, logger, QueueAudio);
        }

        _audioSocket.AudioSendStatusChanged += OnAudioSendStatusChanged;
        _audioSocket.AudioMediaReceived += OnAudioMediaReceived;

        // La reconnaissance vocale démarre dès la création du flux : les tampons reçus sont mis en file.
        _speechService?.Start();
    }

    /// <summary>Arrête le flux média (idempotent).</summary>
    public async Task ShutdownAsync()
    {
        if (Interlocked.Exchange(ref _shutdown, 1) == 1)
        {
            return;
        }

        _logger.LogInformation("Arrêt du flux média de l'appel.");

        _audioSocket.AudioSendStatusChanged -= OnAudioSendStatusChanged;
        _audioSocket.AudioMediaReceived -= OnAudioMediaReceived;

        if (_speechService != null)
        {
            try
            {
                await _speechService.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Erreur lors de l'arrêt du service vocal.");
            }
        }

        _pendingAudio.Writer.TryComplete();
        try
        {
            await _audioWriterTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erreur lors de l'arrêt de la file audio.");
        }

        if (_player != null)
        {
            await _enqueueLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await _player.ShutdownAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Erreur lors de l'arrêt du lecteur audio.");
            }
            finally
            {
                _enqueueLock.Release();
            }
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ = ShutdownAsync().ForgetAndLogExceptionAsync(GraphLogger, "Arrêt du flux média");
        }

        base.Dispose(disposing);
    }

    /// <summary>Met en file des tampons à émettre (ordre garanti par la file unique).</summary>
    private void QueueAudio(List<AudioMediaBuffer> buffers)
    {
        if (buffers.Count == 0)
        {
            return;
        }

        if (Volatile.Read(ref _shutdown) != 0 || !_pendingAudio.Writer.TryWrite(buffers))
        {
            AudioBufferFactory.DisposeAll(buffers);
        }
    }

    private async Task ConsumePendingAudioAsync()
    {
        await foreach (var buffers in _pendingAudio.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            await EnqueueAsync(buffers).ConfigureAwait(false);
        }
    }

    private void OnAudioSendStatusChanged(object? sender, AudioSendStatusChangedEventArgs e)
    {
        _logger.LogTrace("Statut d'envoi audio : {Status}", e.MediaSendStatus);
        if (e.MediaSendStatus != MediaSendStatus.Active)
        {
            return;
        }

        if (Interlocked.Exchange(ref _greetingSent, 1) == 0)
        {
            SendGreeting();
        }
    }

    private void SendGreeting()
    {
        if (_speechService == null || string.IsNullOrWhiteSpace(_settings.GreetingText))
        {
            return;
        }

        // Message d'accueil pré-généré au démarrage : lecture immédiate au décrochage.
        if (SpeechService.TryGetGreetingAudio(_settings, out var greetingPcm))
        {
            _logger.LogInformation("Envoi du message d'accueil (pré-généré).");
            QueueAudio(AudioBufferFactory.FromPcm(greetingPcm, _logger));
            return;
        }

        _logger.LogInformation("Envoi du message d'accueil.");
        _ = _speechService.SpeakAsync(_settings.GreetingText!).ForgetAndLogExceptionAsync(GraphLogger, "Envoi du message d'accueil");
    }

    private void OnAudioMediaReceived(object? sender, AudioMediaReceivedEventArgs e)
    {
        try
        {
            var buffer = e.Buffer;
            if (buffer == null)
            {
                return;
            }

            var length = (int)buffer.Length;
            if (length <= 0)
            {
                return;
            }

            if (_speechService != null)
            {
                // SpeechService copie immédiatement les octets avant le Dispose du tampon.
                _speechService.PushAudio(buffer);
            }
            else
            {
                // Mode Echo : on renvoie l'audio reçu tel quel dans l'appel.
                var bytes = new byte[length];
                Marshal.Copy(buffer.Data, bytes, 0, length);
                QueueAudio(AudioBufferFactory.FromPcm(bytes, _logger));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors du traitement d'un tampon audio reçu.");
        }
        finally
        {
            try
            {
                e.Buffer?.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Erreur lors de la libération du tampon audio reçu.");
            }
        }
    }

    private async Task EnqueueAsync(List<AudioMediaBuffer> buffers)
    {
        if (buffers.Count == 0)
        {
            return;
        }

        if (_player == null || Volatile.Read(ref _shutdown) != 0)
        {
            AudioBufferFactory.DisposeAll(buffers);
            return;
        }

        await _enqueueLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _shutdown) != 0)
            {
                AudioBufferFactory.DisposeAll(buffers);
                return;
            }

            await _player.EnqueueBuffersAsync(buffers, new List<VideoMediaBuffer>()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AudioBufferFactory.DisposeAll(buffers);
            _logger.LogError(ex, "Erreur lors de la mise en file des tampons audio.");
        }
        finally
        {
            _enqueueLock.Release();
        }
    }
}
