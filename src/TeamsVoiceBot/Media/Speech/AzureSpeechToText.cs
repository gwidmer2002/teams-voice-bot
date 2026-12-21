using Microsoft.CognitiveServices.Speech;
using Microsoft.CognitiveServices.Speech.Audio;

namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Reconnaissance vocale via Azure AI Speech (flux continu push, PCM 16 kHz mono).
/// </summary>
public sealed class AzureSpeechToText : ISpeechToText
{
    private readonly ILogger _logger;
    private readonly PushAudioInputStream _inputStream;
    private readonly AudioConfig _audioConfig;
    private readonly SpeechRecognizer _recognizer;
    private int _started;
    private int _disposed;

    public AzureSpeechToText(string? subscriptionKey, string? region, string language, ILogger logger)
    {
        _logger = logger;

        var config = SpeechConfig.FromSubscription(subscriptionKey, region);
        config.SpeechRecognitionLanguage = language;

        _inputStream = AudioInputStream.CreatePushStream(AudioStreamFormat.GetWaveFormatPCM(16000, 16, 1));
        _audioConfig = AudioConfig.FromStreamInput(_inputStream);
        _recognizer = new SpeechRecognizer(config, _audioConfig);
    }

    public event Action<string>? UtteranceRecognized;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        _recognizer.Recognized += OnRecognized;
        _recognizer.Canceled += OnCanceled;
        _recognizer.SessionStarted += (_, e) => _logger.LogDebug("Azure STT : session démarrée ({SessionId}).", e.SessionId);
        _recognizer.SessionStopped += (_, e) => _logger.LogDebug("Azure STT : session arrêtée ({SessionId}).", e.SessionId);

        _ = Task.Run(async () =>
        {
            try
            {
                await _recognizer.StartContinuousRecognitionAsync().ConfigureAwait(false);
                _logger.LogInformation("Reconnaissance vocale Azure démarrée.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Impossible de démarrer la reconnaissance vocale Azure.");
            }
        });
    }

    public void PushAudio(byte[] pcm16KhzMono)
    {
        if (Volatile.Read(ref _disposed) != 0 || pcm16KhzMono.Length == 0)
        {
            return;
        }

        try
        {
            _inputStream.Write(pcm16KhzMono);
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _logger.LogError(ex, "Erreur lors de l'envoi d'un tampon audio vers Azure Speech.");
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        if (Volatile.Read(ref _started) == 1)
        {
            try
            {
                _recognizer.StopContinuousRecognitionAsync().Wait(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Arrêt de la reconnaissance vocale Azure non confirmé.");
            }
        }

        TryDispose(() => _inputStream.Close(), "fermeture du flux d'entrée");
        TryDispose(_recognizer.Dispose, "libération du recognizer");
        TryDispose(_audioConfig.Dispose, "libération de la configuration audio");
        TryDispose(_inputStream.Dispose, "libération du flux d'entrée");
    }

    private void OnRecognized(object? sender, SpeechRecognitionEventArgs e)
    {
        if (e.Result?.Reason == ResultReason.RecognizedSpeech && !string.IsNullOrWhiteSpace(e.Result.Text))
        {
            UtteranceRecognized?.Invoke(e.Result.Text);
        }
    }

    private void OnCanceled(object? sender, SpeechRecognitionCanceledEventArgs e)
    {
        if (e.Reason == CancellationReason.Error)
        {
            _logger.LogError(
                "Reconnaissance Azure annulée sur erreur : code={ErrorCode}, détails={ErrorDetails}.",
                e.ErrorCode,
                e.ErrorDetails);
        }
    }

    private void TryDispose(Action action, string description)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Erreur mineure lors de la {Description}.", description);
        }
    }
}
