using System.Runtime.InteropServices;
using Microsoft.Graph.Communications.Calls.Media;
using Microsoft.Skype.Bots.Media;
using TeamsVoiceBot.Media.Speech;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Media;

/// <summary>
/// Chaîne vocale d'un appel : reconnaissance vocale sur le flux audio entrant, génération
/// d'une réponse (écho ou LLM) puis synthèse vocale renvoyée dans l'appel.
/// Les moteurs STT/TTS sont fournis par <see cref="SpeechEngineFactory"/> (Azure AI Speech ou local open source).
/// </summary>
public sealed class SpeechService : IAsyncDisposable
{
    private readonly ISpeechToText _stt;
    private readonly ITextToSpeech _tts;
    private readonly IConversationService _conversation;
    private readonly ILogger _logger;
    private readonly Action<List<AudioMediaBuffer>> _sendAudio;

    // Sérialise les réponses vocales : une seule synthèse/réponse à la fois par appel.
    private readonly SemaphoreSlim _replyLock = new(1, 1);
    private int _disposed;

    /// <param name="conversation">Service générant la réponse textuelle (écho ou LLM).</param>
    /// <param name="engineFactory">Fabrique des moteurs de reconnaissance et de synthèse vocales.</param>
    /// <param name="logger">Journal.</param>
    /// <param name="sendAudio">Callback chargé de transmettre les tampons audio à Teams.</param>
    public SpeechService(
        IConversationService conversation,
        SpeechEngineFactory engineFactory,
        ILogger logger,
        Action<List<AudioMediaBuffer>> sendAudio)
    {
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

    private async Task SynthesizeAndSendAsync(string text)
    {
        var pcm = await _tts.SynthesizePcm16kAsync(text).ConfigureAwait(false);
        if (pcm.Length == 0)
        {
            _logger.LogWarning("La synthèse vocale n'a produit aucun audio.");
            return;
        }

        var buffers = AudioBufferFactory.FromPcm(pcm, _logger);
        if (buffers.Count == 0)
        {
            return;
        }

        _logger.LogDebug("Envoi de {Count} tampons audio synthétisés ({Seconds:N1} s).", buffers.Count, buffers.Count * 0.020);
        _sendAudio(buffers);
    }
}
