namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Synthèse vocale : convertit un texte en PCM 16 bits mono, émis au fil de l'eau
/// (le premier fragment audio arrive bien avant la fin de la phrase).
/// </summary>
public interface ITextToSpeech : IDisposable
{
    /// <summary>Taux d'échantillonnage (Hz) des fragments PCM émis.</summary>
    int SampleRate { get; }

    /// <summary>
    /// Synthétise le texte et transmet les fragments PCM 16 bits mono via <paramref name="onPcmChunk"/>
    /// dès qu'ils sont disponibles. La tâche se termine à la fin de la phrase.
    /// </summary>
    Task SynthesizeAsync(string text, Action<byte[]> onPcmChunk, CancellationToken cancellationToken = default);
}
