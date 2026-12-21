using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Skype.Bots.Media;
using TeamsVoiceBot.Media;
using TeamsVoiceBot.Media.Speech;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Tests;

/// <summary>
/// Vérifie la durée de l'audio produit par la chaîne SpeechService complète
/// (Piper -> rééchantillonnage en flux -> trames de 20 ms). Ignoré si tools/ est absent.
/// </summary>
public sealed class SpeechPipelineIntegrationTests
{
    private static readonly string ToolsRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools"));

    private static string PiperExe => Path.Combine(ToolsRoot, "piper", "piper.exe");
    private static string PiperVoice => Path.Combine(ToolsRoot, "voices", "fr_FR-tom-medium.onnx");
    private static string VoskModel => Path.Combine(ToolsRoot, "vosk", "vosk-model-small-fr-0.22");

    [Fact]
    public async Task SpeakAsync_SentAudioDuration_MatchesRealSpeechDuration()
    {
        if (!File.Exists(PiperExe) || !File.Exists(PiperVoice) || !Directory.Exists(VoskModel))
        {
            return; // outils locaux absents : test ignoré
        }

        var settings = new AppSettings
        {
            Mode = BotMode.SpeechEcho,
            SpeechProvider = "Local",
            VoskModelPath = VoskModel,
            PiperExePath = PiperExe,
            PiperVoicePath = PiperVoice,
        };

        var engineFactory = new SpeechEngineFactory(settings, NullLoggerFactory.Instance);
        long totalBytes = 0;
        List<AudioMediaBuffer> allBuffers = new();

        var service = new SpeechService(
            settings,
            new EchoConversationService(),
            engineFactory,
            NullLogger<SpeechService>.Instance,
            buffers =>
            {
                foreach (var buffer in buffers)
                {
                    totalBytes += buffer.Length;
                    allBuffers.Add(buffer);
                }
            });

        try
        {
            service.Start();

            // ~4 secondes de parole attendues : la durée envoyée ne doit pas être multipliée par le ratio
            // d'échantillonnage (44 100 / 16 000 = 2,76) si le rééchantillonnage est oublié.
            await service.SpeakAsync("Bonjour, je suis l'assistant Actis.");

            var sentSeconds = totalBytes / 2.0 / 16000;
            Assert.InRange(sentSeconds, 2.0, 6.0);
        }
        finally
        {
            AudioBufferFactory.DisposeAll(allBuffers);
            await service.DisposeAsync();
        }
    }
}
