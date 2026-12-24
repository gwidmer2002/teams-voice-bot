namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Crée les moteurs de reconnaissance et de synthèse vocales pour une langue donnée ("fr" ou "en") :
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

    /// <summary>Crée la paire reconnaissance/synthèse pour la langue demandée.</summary>
    public (ISpeechToText Stt, ITextToSpeech Tts) Create(string languageCode)
    {
        return (CreateStt(languageCode), CreateTts(languageCode));
    }

    /// <summary>Crée le moteur de reconnaissance vocale pour la langue demandée.</summary>
    public ISpeechToText CreateStt(string languageCode)
    {
        var english = LanguageSelection.Normalize(languageCode) == "en";

        if (_settings.UsesAzureSpeech)
        {
            return new AzureSpeechToText(
                _settings.SpeechConfigKey,
                _settings.SpeechConfigRegion,
                english ? "en-US" : _settings.BotLanguage,
                _loggerFactory.CreateLogger<AzureSpeechToText>());
        }

        return new VoskSpeechToText(
            english ? _settings.VoskEnglishModelPath! : _settings.VoskModelPath!,
            _loggerFactory.CreateLogger<VoskSpeechToText>(),
            _settings.VoskEndOfSpeechSilenceMs);
    }

    /// <summary>Crée le moteur de synthèse vocale pour la langue demandée.</summary>
    public ITextToSpeech CreateTts(string languageCode)
    {
        var english = LanguageSelection.Normalize(languageCode) == "en";

        if (_settings.UsesAzureSpeech)
        {
            var englishVoice = string.IsNullOrWhiteSpace(_settings.SpeechVoiceNameEnglish)
                ? "en-US-AriaNeural"
                : _settings.SpeechVoiceNameEnglish;
            return new AzureTextToSpeech(
                _settings.SpeechConfigKey,
                _settings.SpeechConfigRegion,
                english ? "en-US" : _settings.BotLanguage,
                english ? englishVoice : _settings.SpeechVoiceName,
                _loggerFactory.CreateLogger<AzureTextToSpeech>());
        }

        return new PiperTextToSpeech(
            _settings.PiperExePath!,
            english ? _settings.PiperEnglishVoicePath! : _settings.PiperVoicePath!,
            _loggerFactory.CreateLogger<PiperTextToSpeech>());
    }
}
