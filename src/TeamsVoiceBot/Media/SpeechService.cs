using System.Runtime.InteropServices;
using Microsoft.CognitiveServices.Speech;
using Microsoft.CognitiveServices.Speech.Audio;
using Microsoft.Graph.Communications.Calls.Media;
using Microsoft.Skype.Bots.Media;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Media;

/// <summary>
/// Chaîne vocale d'un appel : reconnaissance vocale continue sur le flux audio entrant (PCM 16 kHz)
/// via Azure AI Speech, génération d'une réponse, puis synthèse vocale renvoyée dans l'appel.
/// </summary>
public sealed class SpeechService : IAsyncDisposable
{
    private const int InputSampleRate = 16000;

    private readonly AppSettings _settings;
    private readonly IConversationService _conversation;
    private readonly ILogger _logger;
    private readonly Action<List<AudioMediaBuffer>> _sendAudio;

    private readonly SpeechConfig _speechConfig;
    private readonly PushAudioInputStream _audioInputStream;
    private readonly AudioOutputStream _audioOutputStream;
    private readonly AudioConfig _audioInputConfig;
    private readonly AudioConfig _audioOutputConfig;
    private readonly SpeechRecognizer _recognizer;
    private readonly SpeechSynthesizer _synthesizer;

    private readonly SemaphoreSlim _replyLock = new(1, 1);
    private int _started;
    private int _disposed;

    /// <param name="settings">Configuration de l'application.</param>
    /// <param name="conversation">Service générant la réponse textuelle (écho ou LLM).</param>
    /// <param name="logger">Journal.</param>
    /// <param name="sendAudio">Callback chargé de transmettre les tampons audio à Teams.</param>
    public SpeechService(
        AppSettings settings,
        IConversationService conversation,
        ILogger logger,
        Action<List<AudioMediaBuffer>> sendAudio)
    {
        _settings = settings;
        _conversation = conversation;
        _logger = logger;
        _sendAudio = sendAudio;

        _speechConfig = SpeechConfig.FromSubscription(settings.SpeechConfigKey!, settings.SpeechConfigRegion!);
        _speechConfig.SpeechRecognitionLanguage = settings.BotLanguage;
        _speechConfig.SpeechSynthesisLanguage = settings.BotLanguage;

        // Sortie WAV PCM 16 kHz mono 16 bits : format directement exploitable par le média Teams.
        _speechConfig.SetSpeechSynthesisOutputFormat(SpeechSynthesisOutputFormat.Riff16Khz16BitMonoPcm);
        if (!string.IsNullOrWhiteSpace(settings.SpeechVoiceName))
        {
            _speechConfig.SpeechSynthesisVoiceName = settings.SpeechVoiceName;
        }

        _audioInputStream = AudioInputStream.CreatePushStream(AudioStreamFormat.GetWaveFormatPCM(InputSampleRate, 16, 1));
        _audioOutputStream = AudioOutputStream.CreatePullStream();
        _audioInputConfig = AudioConfig.FromStreamInput(_audioInputStream);
        _audioOutputConfig = AudioConfig.FromStreamOutput(_audioOutputStream);

        _recognizer = new SpeechRecognizer(_speechConfig, _audioInputConfig);
        _synthesizer = new SpeechSynthesizer(_speechConfig, _audioOutputConfig);
    }

    /// <summary>Démarre la reconnaissance vocale continue (à appeler une seule fois).</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        _recognizer.Recognizing += OnRecognizing;
        _recognizer.Recognized += OnRecognized;
        _recognizer.Canceled += OnCanceled;
        _recognizer.SessionStarted += OnSessionStarted;
        _recognizer.SessionStopped += OnSessionStopped;

        _ = Task.Run(async () =>
        {
            try
            {
                await _recognizer.StartContinuousRecognitionAsync().ConfigureAwait(false);
                _logger.LogInformation(
                    "Reconnaissance vocale continue démarrée (langue {Language}, voix {Voice}).",
                    _settings.BotLanguage,
                    string.IsNullOrWhiteSpace(_settings.SpeechVoiceName) ? "par défaut" : _settings.SpeechVoiceName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Impossible de démarrer la reconnaissance vocale Azure Speech.");
            }
        });
    }

    /// <summary>
    /// Transmet un tampon audio reçu de Teams à Azure Speech (copie immédiate : le tampon est
    /// libéré par l'appelant dès le retour de cette méthode).
    /// </summary>
    public void PushAudio(AudioMediaBuffer buffer)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            var length = (int)buffer.Length;
            if (length <= 0)
            {
                return;
            }

            var bytes = new byte[length];
            Marshal.Copy(buffer.Data, bytes, 0, length);
            _audioInputStream.Write(bytes);
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _logger.LogError(ex, "Erreur lors de l'envoi d'un tampon audio vers Azure Speech.");
            }
        }
    }

    /// <summary>Prononce un texte avec la voix du bot (message d'accueil, par exemple).</summary>
    public Task SpeakAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Task.CompletedTask;
        }

        return SpeakUnderLockAsync(text);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        // Laisse une éventuelle réponse en cours se terminer (au plus 5 s) avant de libérer les objets natifs.
        var lockTaken = false;
        try
        {
            lockTaken = await _replyLock.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            if (Volatile.Read(ref _started) == 1)
            {
                try
                {
                    await _recognizer.StopContinuousRecognitionAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Arrêt de la reconnaissance vocale non confirmé dans le délai imparti.");
                }
            }
        }
        finally
        {
            if (lockTaken)
            {
                _replyLock.Release();
            }

            TryDispose(_audioInputStream, "fermeture du flux audio d'entrée", closeFirst: true);
            TryDispose(_recognizer, "libération du recognizer");
            TryDispose(_audioInputConfig, "libération de la configuration audio d'entrée");
            TryDispose(_synthesizer, "libération du synthétiseur");
            TryDispose(_audioOutputConfig, "libération de la configuration audio de sortie");
            TryDispose(_audioOutputStream, "libération du flux audio de sortie");
            TryDispose(_audioInputStream, "libération du flux audio d'entrée");
        }
    }

    private async Task SpeakUnderLockAsync(string text)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _replyLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                await SynthesizeAndSendAsync(text).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la synthèse vocale.");
        }
        finally
        {
            _replyLock.Release();
        }
    }

    private async Task HandleUserUtteranceAsync(string text)
    {
        await _replyLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            string? reply;
            try
            {
                reply = await _conversation.RespondAsync(text).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur lors de la génération de la réponse.");
                return;
            }

            if (string.IsNullOrWhiteSpace(reply))
            {
                return;
            }

            _logger.LogInformation("Réponse du bot : {Reply}", reply);
            await SynthesizeAndSendAsync(reply).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors du traitement de la réponse vocale.");
        }
        finally
        {
            _replyLock.Release();
        }
    }

    private async Task SynthesizeAndSendAsync(string text)
    {
        var result = await _synthesizer.SpeakTextAsync(text).ConfigureAwait(false);
        if (result.Reason != ResultReason.SynthesizingAudioCompleted)
        {
            _logger.LogError("Échec de la synthèse vocale : {Reason}.", result.Reason);
            return;
        }

        using var stream = AudioDataStream.FromResult(result);
        var buffers = AudioBufferFactory.FromAudioDataStream(stream, _logger);
        if (buffers.Count == 0)
        {
            _logger.LogWarning("La synthèse vocale n'a produit aucun audio.");
            return;
        }

        _logger.LogDebug("Envoi de {Count} tampons audio synthétisés ({Seconds:N1} s).", buffers.Count, buffers.Count * 0.020);
        _sendAudio(buffers);
    }

    private void OnRecognizing(object? sender, SpeechRecognitionEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(e.Result?.Text))
        {
            _logger.LogTrace("Reconnaissance en cours : {Text}", e.Result.Text);
        }
    }

    private void OnRecognized(object? sender, SpeechRecognitionEventArgs e)
    {
        if (e.Result == null)
        {
            return;
        }

        if (e.Result.Reason == ResultReason.NoMatch)
        {
            _logger.LogDebug("Aucune parole exploitable reconnue.");
            return;
        }

        if (e.Result.Reason != ResultReason.RecognizedSpeech || string.IsNullOrWhiteSpace(e.Result.Text))
        {
            return;
        }

        var text = e.Result.Text;
        _logger.LogInformation("Phrase reconnue : {Text}", text);
        _ = Task.Run(() => HandleUserUtteranceAsync(text));
    }

    private void OnCanceled(object? sender, SpeechRecognitionCanceledEventArgs e)
    {
        if (e.Reason == CancellationReason.Error)
        {
            _logger.LogError(
                "Reconnaissance vocale annulée sur erreur : code={ErrorCode}, détails={ErrorDetails}.",
                e.ErrorCode,
                e.ErrorDetails);
        }
        else
        {
            _logger.LogInformation("Reconnaissance vocale annulée : {Reason}.", e.Reason);
        }
    }

    private void OnSessionStarted(object? sender, SessionEventArgs e)
    {
        _logger.LogDebug("Session de reconnaissance vocale démarrée (session {SessionId}).", e.SessionId);
    }

    private void OnSessionStopped(object? sender, SessionEventArgs e)
    {
        _logger.LogDebug("Session de reconnaissance vocale arrêtée (session {SessionId}).", e.SessionId);
    }

    private void TryDispose(IDisposable disposable, string description, bool closeFirst = false)
    {
        try
        {
            if (closeFirst && disposable is PushAudioInputStream pushStream)
            {
                pushStream.Close();
            }

            disposable.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Erreur mineure lors de la {Description}.", description);
        }
    }
}
