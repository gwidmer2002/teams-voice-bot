using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Graph.Communications.Calls.Media;
using Microsoft.Skype.Bots.Media;
using TeamsVoiceBot.Media.Speech;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Media;

/// <summary>
/// Chaîne vocale d'un appel : reconnaissance vocale sur le flux audio entrant, génération
/// d'une réponse (écho, mots-clés ou LLM) puis synthèse vocale renvoyée dans l'appel.
/// L'audio synthétisé est transmis à Teams au fil de l'eau, pendant la synthèse.
/// Si <see cref="AppSettings.AskLanguageOnFirstPrompt"/> est actif, le premier prompt demande la langue
/// (français ou English) : les deux moteurs de reconnaissance écoute jusqu'au choix, puis le moteur
/// (reconnaissance, voix, réponses) de la langue choisie prend le relais pour tout l'appel.
/// </summary>
public sealed class SpeechService : IAsyncDisposable
{
    private const int TargetSampleRate = 16000;

    /// <summary>Nombre de trames de 20 ms regroupées avant d'être remises au lecteur (200 ms).</summary>
    private const int FramesPerBatch = 10;

    private const string FrenchConfirmation = "Très bien, je continue en français. Vous pouvez demander les alarmes, les trunks, ou l'historique.";
    private const string EnglishConfirmation = "Great, I will continue in English. You can ask for alarms, trunks, or call history.";

    /// <summary>Message d'accueil déjà synthétisé (PCM 16 kHz), indexé par configuration de voix.</summary>
    private static readonly ConcurrentDictionary<string, byte[]> GreetingCache = new();

    private readonly AppSettings _settings;
    private readonly IConversationService _conversation;
    private readonly SpeechEngineFactory _engineFactory;
    private readonly ILogger _logger;
    private readonly Action<List<AudioMediaBuffer>> _sendAudio;

    // Sérialise les réponses vocales : une seule synthèse/réponse à la fois par appel.
    private readonly SemaphoreSlim _replyLock = new(1, 1);

    // Protège le remplacement des moteurs (choix de langue) face au thread média qui pousse l'audio.
    private readonly object _engineLock = new();

    private ISpeechToText? _stt;
    private string _sttLanguage = string.Empty;
    private Action<string>? _sttHandler;
    private ISpeechToText? _secondaryStt;
    private string _secondaryLanguage = string.Empty;
    private Action<string>? _secondaryHandler;
    private ITextToSpeech? _tts;
    private volatile string _language;
    private int _awaitingLanguage;
    private int _disposed;

    /// <param name="settings">Configuration de l'application.</param>
    /// <param name="conversation">Service générant la réponse textuelle (écho, mots-clés ou LLM).</param>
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
        _engineFactory = engineFactory;
        _logger = logger;
        _sendAudio = sendAudio;

        _language = LanguageSelection.Normalize(settings.BotLanguage);
        _tts = _engineFactory.CreateTts(_language);

        var primaryLanguage = _language;
        var primaryStt = _engineFactory.CreateStt(primaryLanguage);
        _stt = primaryStt;
        _sttLanguage = primaryLanguage;
        _sttHandler = text => OnUtterance(primaryLanguage, text);
        primaryStt.UtteranceRecognized += _sttHandler;

        if (settings.AskLanguageOnFirstPrompt)
        {
            // Écoute simultanée de l'autre langue jusqu'au choix (« français » / « English »).
            Volatile.Write(ref _awaitingLanguage, 1);
            var secondaryLanguage = primaryLanguage == "fr" ? "en" : "fr";
            var secondaryStt = _engineFactory.CreateStt(secondaryLanguage);
            _secondaryStt = secondaryStt;
            _secondaryLanguage = secondaryLanguage;
            _secondaryHandler = text => OnUtterance(secondaryLanguage, text);
            secondaryStt.UtteranceRecognized += _secondaryHandler;
        }
    }

    /// <summary>Démarre la reconnaissance vocale (à appeler une seule fois).</summary>
    public void Start()
    {
        lock (_engineLock)
        {
            _stt?.Start();
            _secondaryStt?.Start();
        }

        _logger.LogInformation(
            Volatile.Read(ref _awaitingLanguage) == 1
                ? "Chaîne vocale démarrée (choix de la langue en attente : dites « français » ou « English »)."
                : "Chaîne vocale démarrée (langue {Language}).",
            Volatile.Read(ref _awaitingLanguage) == 1 ? null : _language);
    }

    /// <summary>
    /// Pré-génère le message d'accueil (et préchauffe les moteurs vocaux des deux langues) au démarrage
    /// du bot, pour qu'il soit joué immédiatement au décrochage.
    /// </summary>
    public static async Task PrewarmGreetingAsync(AppSettings settings, SpeechEngineFactory engineFactory, ILogger logger)
    {
        if (settings.Mode == BotMode.Echo)
        {
            return;
        }

        var primaryLanguage = LanguageSelection.Normalize(settings.BotLanguage);
        var key = GetGreetingCacheKey(settings);

        try
        {
            if (!string.IsNullOrWhiteSpace(settings.GreetingText) && !GreetingCache.ContainsKey(key))
            {
                using var collected = new MemoryStream();
                var tts = engineFactory.CreateTts(primaryLanguage);
                try
                {
                    var resampler = new StreamingPcmResampler(tts.SampleRate, TargetSampleRate);
                    await tts.SynthesizeAsync(settings.GreetingText!, chunk => collected.Write(resampler.Process(chunk))).ConfigureAwait(false);
                }
                finally
                {
                    tts.Dispose();
                }

                var pcm = collected.ToArray();
                if (pcm.Length > 0)
                {
                    GreetingCache[key] = pcm;
                    logger.LogInformation("Message d'accueil pré-généré ({Seconds:N1} s d'audio).", pcm.Length / 2.0 / TargetSampleRate);
                }
            }

            // Préchauffe le modèle de reconnaissance de la langue principale
            // (le grand modèle Vosk français met plus d'une minute à se charger sur ce serveur).
            using (var warmPrimaryStt = engineFactory.CreateStt(primaryLanguage))
            {
                warmPrimaryStt.Start();
            }

            if (settings.AskLanguageOnFirstPrompt)
            {
                // Préchauffe le modèle de reconnaissance et la voix de l'autre langue.
                var otherLanguage = primaryLanguage == "fr" ? "en" : "fr";
                using (var warmStt = engineFactory.CreateStt(otherLanguage))
                {
                    warmStt.Start();
                }

                var otherTts = engineFactory.CreateTts(otherLanguage);
                try
                {
                    await otherTts.SynthesizeAsync("Hello.", _ => { }).ConfigureAwait(false);
                }
                finally
                {
                    otherTts.Dispose();
                }

                logger.LogInformation("Moteurs vocaux préchauffés pour les deux langues (français et English).");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Préchauffage vocal incomplet ; la synthèse se fera à la demande.");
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
    /// Transmet un tampon audio reçu de Teams au(x) moteur(s) de reconnaissance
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

            lock (_engineLock)
            {
                _stt?.PushAudio(bytes);
                if (Volatile.Read(ref _awaitingLanguage) == 1)
                {
                    _secondaryStt?.PushAudio(bytes);
                }
            }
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
            ISpeechToText? stt;
            ISpeechToText? secondary;
            ITextToSpeech? tts;
            Action<string>? sttHandler;
            Action<string>? secondaryHandler;

            lock (_engineLock)
            {
                stt = _stt;
                secondary = _secondaryStt;
                tts = _tts;
                sttHandler = _sttHandler;
                secondaryHandler = _secondaryHandler;
                _stt = null;
                _secondaryStt = null;
                _tts = null;
                _sttHandler = null;
                _secondaryHandler = null;
                Volatile.Write(ref _awaitingLanguage, 0);
            }

            if (stt != null && sttHandler != null)
            {
                stt.UtteranceRecognized -= sttHandler;
            }

            if (secondary != null && secondaryHandler != null)
            {
                secondary.UtteranceRecognized -= secondaryHandler;
            }

            TryDispose(stt, "moteur de reconnaissance");
            TryDispose(secondary, "moteur de reconnaissance secondaire");
            TryDispose(tts, "moteur de synthèse");
        }
        finally
        {
            if (lockTaken)
            {
                _replyLock.Release();
            }
        }
    }

    // ---------------------------------------------------------------------
    // Reconnaissance et choix de langue
    // ---------------------------------------------------------------------

    private void OnUtterance(string recognizerLanguage, string text)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Volatile.Read(ref _awaitingLanguage) == 1)
        {
            _ = Task.Run(() => HandleLanguageSelectionAsync(recognizerLanguage, text));
            return;
        }

        // Ignore les événements tardifs d'un recognizer qui n'est plus la langue active.
        if (!string.Equals(recognizerLanguage, _language, StringComparison.Ordinal))
        {
            return;
        }

        _logger.LogInformation("Phrase reconnue : {Text}", text);
        _ = Task.Run(() => HandleUserUtteranceAsync(text));
    }

    private async Task HandleLanguageSelectionAsync(string recognizerLanguage, string text)
    {
        await _replyLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _awaitingLanguage) == 0)
            {
                return;
            }

            if (!LanguageSelection.TryDetect(text, out var chosenLanguage))
            {
                _logger.LogDebug("Choix de langue non reconnu ({Recognizer}) : {Text}", recognizerLanguage, text);
                return;
            }

            _logger.LogInformation("Langue choisie : {Language}", chosenLanguage == "en" ? "English" : "français");
            ActivateLanguage(chosenLanguage);

            var confirmation = chosenLanguage == "en" ? EnglishConfirmation : FrenchConfirmation;
            await SynthesizeAndSendAsync(confirmation).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors du choix de la langue.");
        }
        finally
        {
            _replyLock.Release();
        }
    }

    /// <summary>
    /// Bascule l'appel sur la langue choisie : conserve le recognizer déjà chargé pour cette langue,
    /// libère l'autre, et remplace la voix de synthèse par celle de la langue choisie.
    /// </summary>
    private void ActivateLanguage(string chosenLanguage)
    {
        ISpeechToText? sttToDispose = null;
        ISpeechToText? secondaryToDispose = null;
        ITextToSpeech? ttsToDispose;
        Action<string>? oldPrimaryHandler;
        Action<string>? oldSecondaryHandler;

        lock (_engineLock)
        {
            oldPrimaryHandler = _sttHandler;
            oldSecondaryHandler = _secondaryHandler;

            if (chosenLanguage == _secondaryLanguage && _secondaryStt != null)
            {
                // Promotion du recognizer secondaire, déjà entraîné sur la langue choisie.
                sttToDispose = _stt;
                _stt = _secondaryStt;
                _sttLanguage = _secondaryLanguage;
                _sttHandler = _secondaryHandler;
                _secondaryStt = null;
                _secondaryLanguage = string.Empty;
                _secondaryHandler = null;
                oldSecondaryHandler = null; // conservé comme handler du recognizer actif
            }
            else
            {
                secondaryToDispose = _secondaryStt;
                _secondaryStt = null;
                _secondaryLanguage = string.Empty;
                _secondaryHandler = null;
            }

            _language = chosenLanguage;
            Volatile.Write(ref _awaitingLanguage, 0);

            ttsToDispose = _tts;
            _tts = _engineFactory.CreateTts(chosenLanguage);
        }

        if (sttToDispose != null && oldPrimaryHandler != null)
        {
            sttToDispose.UtteranceRecognized -= oldPrimaryHandler;
        }

        if (secondaryToDispose != null && oldSecondaryHandler != null)
        {
            secondaryToDispose.UtteranceRecognized -= oldSecondaryHandler;
        }

        TryDispose(sttToDispose, "moteur de reconnaissance de l'ancienne langue");
        TryDispose(secondaryToDispose, "moteur de reconnaissance secondaire");
        TryDispose(ttsToDispose, "moteur de synthèse de l'ancienne langue");
    }

    // ---------------------------------------------------------------------
    // Réponses vocales
    // ---------------------------------------------------------------------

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

    private async Task HandleUserUtteranceAsync(string text)
    {
        await _replyLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _awaitingLanguage) == 1)
            {
                return;
            }

            string? reply;
            try
            {
                reply = await _conversation.RespondAsync(text, _language).ConfigureAwait(false);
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
        var tts = _tts ?? throw new InvalidOperationException("Aucun moteur de synthèse vocal actif.");
        var resampler = new StreamingPcmResampler(tts.SampleRate, TargetSampleRate);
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

        await tts.SynthesizeAsync(text, chunk => Deliver(resampler.Process(chunk))).ConfigureAwait(false);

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

    private void TryDispose(IDisposable? disposable, string description)
    {
        if (disposable == null)
        {
            return;
        }

        try
        {
            disposable.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Erreur mineure lors de la libération du {Description}.", description);
        }
    }
}
