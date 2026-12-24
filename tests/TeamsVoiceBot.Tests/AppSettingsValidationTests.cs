namespace TeamsVoiceBot.Tests;

public sealed class AppSettingsValidationTests
{
    private static readonly string LocalEngineRoot = Path.Combine(Path.GetTempPath(), "TeamsVoiceBotTests", Guid.NewGuid().ToString("N"));

    /// <summary>Crée des fichiers/dossiers factices pour les moteurs vocaux locaux (FR + EN).</summary>
    private static void EnsureLocalEnginePaths(AppSettings settings)
    {
        foreach (var directory in new[] { "vosk-fr", "vosk-en" })
        {
            Directory.CreateDirectory(Path.Combine(LocalEngineRoot, directory));
        }

        Directory.CreateDirectory(Path.Combine(LocalEngineRoot, "piper"));
        var piperExe = Path.Combine(LocalEngineRoot, "piper", "piper.exe");
        if (!File.Exists(piperExe)) File.WriteAllBytes(piperExe, []);
        foreach (var voice in new[] { "fr.onnx", "en.onnx" })
        {
            var path = Path.Combine(LocalEngineRoot, voice);
            if (!File.Exists(path)) File.WriteAllBytes(path, []);
        }

        settings.VoskModelPath = Path.Combine(LocalEngineRoot, "vosk-fr");
        settings.VoskEnglishModelPath = Path.Combine(LocalEngineRoot, "vosk-en");
        settings.PiperExePath = piperExe;
        settings.PiperVoicePath = Path.Combine(LocalEngineRoot, "fr.onnx");
        settings.PiperEnglishVoicePath = Path.Combine(LocalEngineRoot, "en.onnx");
    }

    private static AppSettings ValidProduction(BotMode mode = BotMode.Echo)
    {
        return new AppSettings
        {
            AadAppId = "33333333-3333-3333-3333-333333333333",
            AadAppSecret = "secret",
            ServiceDnsName = "bot.contoso.com",
            CertificateThumbprint = "AABBCCDD",
            UseLocalDevSettings = false,
            Mode = mode,
            SpeechConfigKey = mode == BotMode.Echo ? null : "speech-key",
            SpeechConfigRegion = mode == BotMode.Echo ? null : "francecentral",
            LlmEndpoint = mode == BotMode.Assistant ? "https://api.openai.com/v1/chat/completions" : null,
            LlmApiKey = mode == BotMode.Assistant ? "llm-key" : null,
            LlmModel = mode == BotMode.Assistant ? "gpt-4o-mini" : null,
        };
    }

    private static AppSettings ValidLocalDev(BotMode mode = BotMode.Echo)
    {
        var settings = ValidProduction(mode);
        settings.UseLocalDevSettings = true;
        settings.ServiceDnsName = "bot.example.com";
        settings.MediaDnsName = "media.example.com";
        settings.MediaInstanceExternalPort = 12332;

        // Sans clé Speech, les modes vocaux basculent automatiquement sur les moteurs locaux (Vosk + Piper).
        settings.SpeechConfigKey = null;
        settings.SpeechConfigRegion = null;
        settings.SpeechProvider = "Auto";
        EnsureLocalEnginePaths(settings);
        return settings;
    }

    [Fact]
    public void ValidProduction_DefaultsMediaDnsNameToServiceDnsName()
    {
        var settings = ValidProduction();
        settings.ApplyLocalDevOverrides();

        Assert.Equal("bot.contoso.com", settings.MediaDnsName);
        Assert.Equal(443, settings.BotInstanceExternalPort);
        Assert.Empty(AppSettingsValidation.Validate(settings));
    }

    [Fact]
    public void ApplyLocalDevOverrides_ForcesSingleInternalPortAndExternal443()
    {
        var settings = ValidLocalDev();
        settings.BotCallingInternalPort = 9442;
        settings.BotInternalPort = 9441;

        settings.ApplyLocalDevOverrides();

        Assert.Equal(443, settings.BotInstanceExternalPort);
        Assert.Equal(9442, settings.BotInternalPort);
        Assert.Equal("media.example.com", settings.MediaDnsName);
        Assert.Empty(AppSettingsValidation.Validate(settings));
    }

    [Fact]
    public void LocalDev_WithoutMediaDnsName_IsRejected()
    {
        var settings = ValidLocalDev();
        settings.MediaDnsName = null;
        settings.ApplyLocalDevOverrides();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Contains(errors, e => e.Contains("MediaDnsName", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingRequiredValues_AreAllReported()
    {
        var settings = new AppSettings();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Contains(errors, e => e.Contains("AadAppId", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("AadAppSecret", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("ServiceDnsName", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("CertificateThumbprint", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("MediaDnsName", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("https://bot.contoso.com")]
    [InlineData("bot.contoso.com/api")]
    public void ServiceDnsName_WithSchemeOrPath_IsRejected(string serviceDnsName)
    {
        var settings = ValidProduction();
        settings.ServiceDnsName = serviceDnsName;
        settings.ApplyLocalDevOverrides();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Contains(errors, e => e.Contains("ServiceDnsName", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70000)]
    [InlineData(-1)]
    public void InvalidPort_IsRejected(int port)
    {
        var settings = ValidProduction();
        settings.MediaInternalPort = port;
        settings.ApplyLocalDevOverrides();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Contains(errors, e => e.Contains("MediaInternalPort", StringComparison.Ordinal));
    }

    [Fact]
    public void InvalidCloud_IsRejected()
    {
        var settings = ValidProduction();
        settings.Cloud = "Mars";
        settings.ApplyLocalDevOverrides();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Contains(errors, e => e.Contains("Cloud", StringComparison.Ordinal));
    }

    [Fact]
    public void SpeechModes_WithAzureProvider_RequireSpeechKeyAndRegion()
    {
        var settings = ValidProduction(BotMode.SpeechEcho);
        settings.SpeechProvider = "Azure";
        settings.SpeechConfigKey = null;
        settings.SpeechConfigRegion = null;
        settings.ApplyLocalDevOverrides();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Contains(errors, e => e.Contains("SpeechConfigKey", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("SpeechConfigRegion", StringComparison.Ordinal));
    }

    [Fact]
    public void SpeechModes_WithoutSpeechKey_FallBackToLocalEnginesAndRequireTheirPaths()
    {
        // SpeechProvider=Auto sans clé Speech => moteurs locaux (Vosk + Piper).
        var settings = ValidProduction(BotMode.SpeechEcho);
        settings.SpeechConfigKey = null;
        settings.SpeechConfigRegion = null;
        settings.ApplyLocalDevOverrides();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Contains(errors, e => e.Contains("VoskModelPath", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("PiperExePath", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("PiperVoicePath", StringComparison.Ordinal));
        // Le choix de langue au premier prompt est actif par défaut : les moteurs anglais sont requis.
        Assert.Contains(errors, e => e.Contains("VoskEnglishModelPath", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("PiperEnglishVoicePath", StringComparison.Ordinal));
    }

    [Fact]
    public void LocalEngines_WithLanguageSelection_RequireEnglishAssets()
    {
        var settings = ValidLocalDev(BotMode.SpeechEcho);
        settings.AskLanguageOnFirstPrompt = true;
        settings.VoskEnglishModelPath = null;
        settings.PiperEnglishVoicePath = null;
        settings.ApplyLocalDevOverrides();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Contains(errors, e => e.Contains("VoskEnglishModelPath", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("PiperEnglishVoicePath", StringComparison.Ordinal));
    }

    [Fact]
    public void LocalEngines_WithoutLanguageSelection_DoNotRequireEnglishAssets()
    {
        var settings = ValidLocalDev(BotMode.SpeechEcho);
        settings.AskLanguageOnFirstPrompt = false;
        settings.VoskEnglishModelPath = null;
        settings.PiperEnglishVoicePath = null;
        settings.ApplyLocalDevOverrides();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Empty(errors);
    }

    [Fact]
    public void InvalidSpeechProvider_IsRejected()
    {
        var settings = ValidProduction(BotMode.SpeechEcho);
        settings.SpeechProvider = "Siri";
        settings.ApplyLocalDevOverrides();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Contains(errors, e => e.Contains("SpeechProvider", StringComparison.Ordinal));
    }

    [Fact]
    public void AssistantMode_RequiresLlmSettings()
    {
        var settings = ValidProduction(BotMode.Assistant);
        settings.LlmEndpoint = "not-an-url";
        settings.LlmApiKey = null;
        settings.LlmModel = null;
        settings.ApplyLocalDevOverrides();

        var errors = AppSettingsValidation.Validate(settings);

        Assert.Contains(errors, e => e.Contains("LlmEndpoint", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("LlmApiKey", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("LlmModel", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(BotMode.Echo)]
    [InlineData(BotMode.SpeechEcho)]
    [InlineData(BotMode.Assistant)]
    public void CompleteConfiguration_IsValid(BotMode mode)
    {
        var production = ValidProduction(mode);
        production.ApplyLocalDevOverrides();
        var localDev = ValidLocalDev(mode);
        localDev.ApplyLocalDevOverrides();

        Assert.Empty(AppSettingsValidation.Validate(production));
        Assert.Empty(AppSettingsValidation.Validate(localDev));
    }
}
