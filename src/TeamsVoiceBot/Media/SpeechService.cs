using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Graph.Communications.Calls.Media;
using Microsoft.Skype.Bots.Media;
using TeamsVoiceBot.Media.Speech;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Media;

/// <summary>
/// Chaîne vocale d'un appel : reconnaissance vocale sur le flux audio entrant, génération
/// d'une réponse (écho ou LLM) puis synthèse vocale renvoyée dans l'appel.
/// L'audio synthétisé est transmis à Teams au fil de l'eau, pendant la synthèse.
/// Les moteurs STT/TTS sont fournis par <see cref="SpeechEngineFactory"/> (Azure AI Speech ou local open source).
/// </summary>
public sealed class SpeechService : IAsyncDisposable
{
    private const int TargetSampleRate = 16000;

    /// <summary>Nombre de trames de 20 ms regroupées avant d'être remises au lecteur (200 ms).</summary>
    private const int FramesPerBatch = 10;

    /// <summary>Message d'accueil déjà synthétisé (PCM 16 kHz), indexé par configuration de voix.</summary>
    private static readonly ConcurrentDictionary<string, byte[]> GreetingCache = new();

    private readonly ISpeechToText _stt;
    private readonly ITextToSpeech _tts;
    private readonly IConversationService _conversation;
    private readonly ILogger _logger;
    private readonly Action<List<AudioMediaBuffer>> _sendAudio;
    private readonly AppSettings _settings;

    // Sérialise les réponses vocales : une seule synthèse/réponse à la fois par appel.
    private readonly SemaphoreSlim _replyLock = new(1, 1);
    private int _disposed;

    /// <param name="settings">Configuration de l'application.</param>
    /// <param name="conversation">Service générant la réponse textuelle (écho ou LLM).</param>
    /// <param name="engineFactory">Fabrique des moteurs de reconnaissance et de synthèse vocales.</param>
    /// <param name="logger">Journal.</param>
    /// <param name="sendAudio">Callback chargé de transmettre les tampons audio à Teams.</param>
    public SpeechService(
        AppSettings settings,
        IConversationService conversation,
        SpeechEngineFactory engineFactory,
        ILogger logger,
        Action<List<AudioMediaBuffer>> sendAudio)
    {
        _settings = settings;
        _conversation = conversation;
        _logger = logger;
        _sendAudio = sendAudio;

        (_stt, _tts) = engineFactory.Create();
        _stt.UtteranceRecognized += OnUtteranceRecognized;
    }

    /// <summary>Démarre la reconnaissance vocale (à appeler une seule fois).</summary>
    public void Start()
    {
        _stt.Start();
        _logger.LogInformation("Chaîne vocale démarrée.");
    }

    /// <summary>
    /// Pré-génère le message d'accueil (et préchauffe les moteurs vocaux) au démarrage du bot,
    /// pour qu'il soit joué immédiatement au décrochage.
    /// </summary>
    public static async Task PrewarmGreetingAsync(AppSettings settings, SpeechEngineFactory engineFactory, ILogger logger)
    {
        if (settings.Mode == BotMode.Echo || string.IsNullOrWhiteSpace(settings.GreetingText))
        {
            return;
        }

        var key = GetGreetingCacheKey(settings);
        if (GreetingCache.ContainsKey(key))
        {
            return;
        }

        try
        {
            using var collected = new MemoryStream();
            var service = new SpeechService(settings, new EchoConversationService(), engineFactory, logger, buffers =>
            {
                foreach (var buffer in buffers)
                {
                    var bytes = new byte[buffer.Length];
                    Marshal.Copy(buffer.Data, bytes, 0, bytes.Length);
                    collected.Write(bytes);
                    buffer.Dispose();
                }
            });

            await service.SpeakAsync(settings.GreetingText!).ConfigureAwait(false);
            await service.DisposeAsync().ConfigureAwait(false);

            var pcm = collected.ToArray();
            if (pcm.Length > 0)
            {
                GreetingCache[key] = pcm;
                logger.LogInformation("Message d'accueil pré-généré ({Seconds:N1} s d'audio).", pcm.Length / 2.0 / TargetSampleRate);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Pré-génération du message d'accueil impossible ; il sera synthétisé au décrochage.");
        }
    }

    /// <summary>Récupère le message d'accueil pré-généré, s'il est disponible.</summary>
    public static bool TryGetGreetingAudio(AppSettings settings, out byte[] pcm16k)
    {
        return GreetingCache.TryGetValue(GetGreetingCacheKey(settings), out pcm16k!);
    }

    private static string GetGreetingCacheKey(AppSettings settings)
    {
        return string.Join(
            '|',
            settings.GreetingText,
            settings.PiperVoicePath,
            settings.SpeechVoiceName,
            settings.BotLanguage);
    }

    /// <summary>
    /// Transmet un tampon audio reçu de Teams au moteur de reconnaissance
    /// (copie immédiate : le tampon est libéré par l'appelant dès le retour).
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
            _stt.PushAudio(bytes);
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _logger.LogError(ex, "Erreur lors de l'envoi d'un tampon audio au moteur de reconnaissance.");
            }
        }
    }

    /// <summary>Prononce un texte avec la voix du bot (message d'accueil, par exemple).</summary>
    public Task SpeakAsync(string text)
    {
        return string.IsNullOrWhiteSpace(text) ? Task.CompletedTask : SpeakTextAsync(text);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        // Laisse une éventuelle réponse en cours se terminer (au plus 5 s).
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
            _stt.UtteranceRecognized -= OnUtteranceRecognized;

            try
            {
                _stt.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Erreur mineure lors de la libération du moteur de reconnaissance.");
            }

            try
            {
                _tts.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Erreur mineure lors de la libération du moteur de synthèse.");
            }
        }
        finally
        {
            if (lockTaken)
            {
                _replyLock.Release();
            }
        }
    }

    private async Task SpeakTextAsync(string text)
    {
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

    private void OnUtteranceRecognized(string text)
    {
        _logger.LogInformation("Phrase reconnue : {Text}", text);
        _ = Task.Run(() => HandleUserUtteranceAsync(text));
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

    /// <summary>
    /// Synthétise le texte et envoie l'audio à Teams au fur et à mesure :
    /// rééchantillonnage continu vers 16 kHz, regroupement en trames de 20 ms,
    /// puis lots de 200 ms remis au lecteur pour un démarrage rapide de la lecture.
    /// </summary>
    private async Task SynthesizeAndSendAsync(string text)
    {
        var resampler = new StreamingPcmResampler(_tts.SampleRate, TargetSampleRate);
        var pending = new List<byte>(AudioBufferFactory.FrameBytes);
        var batch = new List<AudioMediaBuffer>();
        var nextTick = DateTime.UtcNow.Ticks;
        var dumpDir = Environment.GetEnvironmentVariable("TEAMSVOICEBOT_AUDIO_DUMP");
        using var dump = string.IsNullOrWhiteSpace(dumpDir) ? null : new MemoryStream();

        void Deliver(byte[] pcm16k)
        {
            dump?.Write(pcm16k);
            pending.AddRange(pcm16k);

            while (pending.Count >= AudioBufferFactory.FrameBytes)
            {
                var frame = pending.GetRange(0, AudioBufferFactory.FrameBytes).ToArray();
                pending.RemoveRange(0, AudioBufferFactory.FrameBytes);
                batch.AddRange(AudioBufferFactory.FromPcm(frame, _logger, nextTick));
                nextTick += AudioBufferFactory.FrameTicks;
            }

            if (batch.Count >= FramesPerBatch && _settings.StreamTtsAudio)
            {
                _sendAudio(batch.ToList());
                batch.Clear();
            }
        }

        await _tts.SynthesizeAsync(text, chunk => Deliver(resampler.Process(chunk))).ConfigureAwait(false);

        // Dernière trame incomplète : complétée par des zéros pour ne pas tronquer la fin de phrase.
        if (pending.Count > 0)
        {
            while (pending.Count < AudioBufferFactory.FrameBytes)
            {
                pending.Add(0);
            }

            batch.AddRange(AudioBufferFactory.FromPcm(pending.ToArray(), _logger, nextTick));
            pending.Clear();
        }

        if (batch.Count > 0)
        {
            _sendAudio(batch.ToList());
            batch.Clear();
        }

        if (dump != null && dump.Length > 0)
        {
            DumpWav(dumpDir!, dump.ToArray(), text);
        }
    }

    /// <summary>Écrit l'audio envoyé dans un WAV 16 kHz mono pour analyse/diagnostic.</summary>
    private void DumpWav(string directory, byte[] pcm16k, string text)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"utterance-{DateTime.Now:yyyyMMdd-HHmmss-fff}.wav");
            using var file = File.Create(path);
            using var writer = new BinaryWriter(file);

            const int rate = TargetSampleRate;
            const short channels = 1;
            const short bits = 16;
            var dataSize = pcm16k.Length;
            writer.Write("RIFF"u8);
            writer.Write(36 + dataSize);
            writer.Write("WAVE"u8);
            writer.Write("fmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write(channels);
            writer.Write(rate);
            writer.Write(rate * channels * bits / 8);
            writer.Write((short)(channels * bits / 8));
            writer.Write(bits);
            writer.Write("data"u8);
            writer.Write(dataSize);
            writer.Write(pcm16k);

            _logger.LogInformation(
                "Audio envoyé archivé : {Path} ({Seconds:N1} s à 16 kHz) pour « {Text} ».",
                path,
                dataSize / 2.0 / rate,
                text);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Impossible d'archiver l'audio envoyé.");
        }
    }
}
