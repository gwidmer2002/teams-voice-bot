using Microsoft.CognitiveServices.Speech;
using Microsoft.CognitiveServices.Speech.Audio;

namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Synthèse vocale via Azure AI Speech, sortie WAV PCM 16 kHz mono convertie en PCM brut.
/// </summary>
public sealed class AzureTextToSpeech : ITextToSpeech
{
    private readonly ILogger _logger;
    private readonly AudioOutputStream _outputStream;
    private readonly AudioConfig _audioConfig;
    private readonly SpeechSynthesizer _synthesizer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;

    public AzureTextToSpeech(string? subscriptionKey, string? region, string language, string? voiceName, ILogger logger)
    {
        _logger = logger;

        var config = SpeechConfig.FromSubscription(subscriptionKey, region);
        config.SpeechSynthesisLanguage = language;
        config.SetSpeechSynthesisOutputFormat(SpeechSynthesisOutputFormat.Riff16Khz16BitMonoPcm);
        if (!string.IsNullOrWhiteSpace(voiceName))
        {
            config.SpeechSynthesisVoiceName = voiceName;
        }

        _outputStream = AudioOutputStream.CreatePullStream();
        _audioConfig = AudioConfig.FromStreamOutput(_outputStream);
        _synthesizer = new SpeechSynthesizer(config, _audioConfig);
    }

    public async Task<byte[]> SynthesizePcm16kAsync(string text, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return [];
            }

            var result = await _synthesizer.SpeakTextAsync(text).ConfigureAwait(false);
            if (result.Reason != ResultReason.SynthesizingAudioCompleted)
            {
                _logger.LogError("Échec de la synthèse vocale Azure : {Reason}.", result.Reason);
                return [];
            }

            using var stream = AudioDataStream.FromResult(result);

            // Sortie Riff16Khz16BitMonoPcm : on ignore l'en-tête RIFF de 44 octets.
            stream.SetPosition(44);
            using var pcm = new MemoryStream();
            var buffer = new byte[640];
            uint read;
            while ((read = stream.ReadData(buffer)) > 0)
            {
                pcm.Write(buffer, 0, (int)read);
            }

            return pcm.ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        try
        {
            _synthesizer.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Erreur mineure lors de la libération du synthétiseur Azure.");
        }

        try
        {
            _audioConfig.Dispose();
            _outputStream.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Erreur mineure lors de la libération des flux audio Azure.");
        }
    }
}
