namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Crée la paire reconnaissance/synthèse vocale selon la configuration :
/// Azure AI Speech (service cloud) ou moteurs locaux open source (Vosk + Piper).
/// </summary>
public sealed class SpeechEngineFactory
{
    private readonly AppSettings _settings;
    private readonly ILoggerFactory _loggerFactory;

    public SpeechEngineFactory(AppSettings settings, ILoggerFactory loggerFactory)
    {
        _settings = settings;
        _loggerFactory = loggerFactory;
    }

    public (ISpeechToText Stt, ITextToSpeech Tts) Create()
    {
        if (_settings.UsesAzureSpeech)
        {
            return (
                new AzureSpeechToText(
                    _settings.SpeechConfigKey,
                    _settings.SpeechConfigRegion,
                    _settings.BotLanguage,
                    _loggerFactory.CreateLogger<AzureSpeechToText>()),
                new AzureTextToSpeech(
                    _settings.SpeechConfigKey,
                    _settings.SpeechConfigRegion,
                    _settings.BotLanguage,
                    _settings.SpeechVoiceName,
                    _loggerFactory.CreateLogger<AzureTextToSpeech>()));
        }

        return (
            new VoskSpeechToText(
                _settings.VoskModelPath!,
                _loggerFactory.CreateLogger<VoskSpeechToText>(),
                _settings.VoskEndOfSpeechSilenceMs),
            new PiperTextToSpeech(
                _settings.PiperExePath!,
                _settings.PiperVoicePath!,
                _loggerFactory.CreateLogger<PiperTextToSpeech>()));
    }
}
