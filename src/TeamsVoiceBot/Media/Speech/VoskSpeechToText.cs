using System.Text.Json;
using Vosk;

namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Reconnaissance vocale locale hors ligne avec Vosk (modèle français, PCM 16 kHz mono).
/// Le modèle est volumineux : il est chargé une seule fois par processus puis partagé entre les appels.
/// </summary>
public sealed class VoskSpeechToText : ISpeechToText
{
    private static readonly object ModelGate = new();
    private static Vosk.Model? _sharedModel;
    private static string? _sharedModelPath;

    private readonly ILogger _logger;
    private readonly VoskRecognizer _recognizer;
    private readonly object _gate = new();
    private int _disposed;

    public VoskSpeechToText(string modelPath, ILogger logger)
    {
        _logger = logger;

        lock (ModelGate)
        {
            if (_sharedModel == null || _sharedModelPath != modelPath)
            {
                Vosk.Vosk.SetLogLevel(-1);
                _logger.LogInformation("Chargement du modèle Vosk depuis {ModelPath}...", modelPath);
                _sharedModel = new Vosk.Model(modelPath);
                _sharedModelPath = modelPath;
                _logger.LogInformation("Modèle Vosk chargé.");
            }
        }

        _recognizer = new VoskRecognizer(_sharedModel, 16000.0f);
    }

    public event Action<string>? UtteranceRecognized;

    public void Start()
    {
        _logger.LogInformation("Reconnaissance vocale locale (Vosk) prête.");
    }

    public void PushAudio(byte[] pcm16KhzMono)
    {
        if (pcm16KhzMono.Length == 0 || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                if (_recognizer.AcceptWaveform(pcm16KhzMono, pcm16KhzMono.Length))
                {
                    var text = ExtractText(_recognizer.Result());
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        UtteranceRecognized?.Invoke(text);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur lors de la reconnaissance vocale Vosk.");
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        lock (_gate)
        {
            try
            {
                _recognizer.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Erreur mineure lors de la libération du recognizer Vosk.");
            }
        }

        // Le modèle partagé n'est volontairement jamais libéré : il est réutilisé par les appels suivants.
    }

    private static string? ExtractText(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("text", out var text) ? text.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
