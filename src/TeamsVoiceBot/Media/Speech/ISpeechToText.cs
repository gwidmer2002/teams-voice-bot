namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Reconnaissance vocale : reçoit du PCM 16 kHz mono 16 bits et émet une phrase complète
/// lorsqu'une fin d'énoncé est détectée.
/// </summary>
public interface ISpeechToText : IDisposable
{
    /// <summary>Phrase reconnue (texte non vide). Peut être déclenché sur un thread interne du moteur.</summary>
    event Action<string>? UtteranceRecognized;

    /// <summary>Démarre la reconnaissance (une seule fois).</summary>
    void Start();

    /// <summary>Alimente le moteur avec un tampon PCM 16 kHz mono 16 bits. Appelable en continu.</summary>
    void PushAudio(byte[] pcm16KhzMono);
}
