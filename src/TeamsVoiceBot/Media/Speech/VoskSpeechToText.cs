using System.Text.Json;
using Vosk;

namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Reconnaissance vocale locale hors ligne avec Vosk (modèle français, PCM 16 kHz mono).
/// La fin d'énoncé est détectée par une analyse d'énergie (silence court et réactif) plutôt que
/// d'attendre uniquement l'endpointer interne de Vosk, ce qui réduit fortement la latence.
/// Le modèle est volumineux : il est chargé une seule fois par processus puis partagé entre les appels.
/// </summary>
public sealed class VoskSpeechToText : ISpeechToText
{
    /// <summary>Seuil RMS (PCM 16 bits) en dessous duquel un tampon est considéré comme du silence.</summary>
    private const double SpeechRmsThreshold = 350;

    private static readonly object ModelGate = new();
    private static Vosk.Model? _sharedModel;
    private static string? _sharedModelPath;

    private readonly ILogger _logger;
    private readonly VoskRecognizer _recognizer;
    private readonly int _endOfSpeechSilenceMs;
    private readonly object _gate = new();

    private int _silenceMs;
    private bool _hasSpeech;
    private int _disposed;

    /// <param name="endOfSpeechSilenceMs">
    /// Durée de silence (ms) après une prise de parole déclenchant la finalisation de la phrase.
    /// Trop courte : risque de couper sur une hésitation ; trop longue : latence perçue.
    /// </param>
    public VoskSpeechToText(string modelPath, ILogger logger, int endOfSpeechSilenceMs = 350)
    {
        _logger = logger;
        _endOfSpeechSilenceMs = Math.Clamp(endOfSpeechSilenceMs, 150, 3000);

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
        _logger.LogInformation(
            "Reconnaissance vocale locale (Vosk) prête (fin d'énoncé après {SilenceMs} ms de silence).",
            _endOfSpeechSilenceMs);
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
                    // L'endpointer de Vosk a lui-même détecté une fin d'énoncé.
                    _logger.LogInformation("Fin d'énoncé détectée par l'endpointer Vosk.");
                    Emit(_recognizer.Result());
                    _hasSpeech = false;
                    _silenceMs = 0;
                    return;
                }

                var rms = ComputeRms(pcm16KhzMono);
                if (rms >= SpeechRmsThreshold)
                {
                    _hasSpeech = true;
                    _silenceMs = 0;
                }
                else if (_hasSpeech)
                {
                    _silenceMs += pcm16KhzMono.Length / 2 * 1000 / 16000;

                    if (_silenceMs >= _endOfSpeechSilenceMs)
                    {
                        // Finalise immédiatement la phrase en cours au lieu d'attendre Vosk.
                        _logger.LogInformation("Fin d'énoncé détectée par le VAD ({SilenceMs} ms de silence).", _silenceMs);
                        Emit(_recognizer.FinalResult());
                        _hasSpeech = false;
                        _silenceMs = 0;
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

    private void Emit(string json)
    {
        var text = ExtractText(json);
        if (!string.IsNullOrWhiteSpace(text))
        {
            UtteranceRecognized?.Invoke(text);
        }
    }

    private static double ComputeRms(byte[] pcm)
    {
        var sampleCount = pcm.Length / 2;
        if (sampleCount == 0)
        {
            return 0;
        }

        double sumOfSquares = 0;
        for (var i = 0; i < sampleCount; i++)
        {
            double sample = BitConverter.ToInt16(pcm, i * 2);
            sumOfSquares += sample * sample;
        }

        return Math.Sqrt(sumOfSquares / sampleCount);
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
