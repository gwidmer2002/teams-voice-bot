namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Synthèse vocale : convertit un texte en PCM 16 kHz mono 16 bits (format attendu par Teams).
/// </summary>
public interface ITextToSpeech : IDisposable
{
    /// <summary>Synthétise le texte et retourne le PCM 16 kHz mono 16 bits.</summary>
    Task<byte[]> SynthesizePcm16kAsync(string text, CancellationToken cancellationToken = default);
}
