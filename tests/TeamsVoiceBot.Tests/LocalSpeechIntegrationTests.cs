using Microsoft.Extensions.Logging.Abstractions;
using TeamsVoiceBot.Media.Speech;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Tests;

/// <summary>
/// Tests de bout en bout des moteurs vocaux locaux (Piper -> Vosk), en français et en anglais.
/// Ignorés silencieusement si les outils locaux ne sont pas présents (tools/ non versionné).
/// </summary>
public sealed class LocalSpeechIntegrationTests
{
    private const string FrenchSentence = "Bonjour, je suis l'assistant Actis.";
    private const string EnglishSentence = "Show me the alarms and the trunk status.";

    private static readonly string ToolsRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools"));

    private static string? PiperExe => Path.Combine(ToolsRoot, "piper", "piper.exe");

    // Voix fr_FR-tom-medium et en_US-lessac-medium : compatibles avec le binaire Piper Windows 2023.11.14-2
    // (les voix siwis/upmc/amy échouent avec ce binaire : phonèmes multi-points de code).
    private static string? PiperVoice => Path.Combine(ToolsRoot, "voices", "fr_FR-tom-medium.onnx");
    private static string? PiperEnglishVoice => Path.Combine(ToolsRoot, "voices", "en_US-lessac-medium.onnx");

    private static string? VoskModel => Path.Combine(ToolsRoot, "vosk", "vosk-model-small-fr-0.22");
    private static string? VoskEnglishModel => Path.Combine(ToolsRoot, "vosk", "vosk-model-small-en-us-0.15");

    private static bool ToolsAvailable =>
        File.Exists(PiperExe) && File.Exists(PiperVoice) && File.Exists(PiperEnglishVoice) &&
        Directory.Exists(VoskModel) && Directory.Exists(VoskEnglishModel);

    private static async Task<byte[]> Synthesize16kAsync(string exePath, string voicePath, string text)
    {
        using var piper = new PiperTextToSpeech(exePath, voicePath, NullLogger.Instance);
        var resampler = new StreamingPcmResampler(piper.SampleRate, 16000);
        var pcm = new List<byte>();
        await piper.SynthesizeAsync(text, chunk => pcm.AddRange(resampler.Process(chunk)));
        return pcm.ToArray();
    }

    private static async Task<string> RecognizeAsync(string modelPath, byte[] pcm, TimeSpan? timeout = null)
    {
        using var vosk = new VoskSpeechToText(modelPath, NullLogger.Instance);
        vosk.Start();

        var recognized = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        vosk.UtteranceRecognized += text => recognized.TrySetResult(text);

        for (var offset = 0; offset < pcm.Length; offset += 640)
        {
            var length = Math.Min(640, pcm.Length - offset);
            vosk.PushAudio(pcm.AsSpan(offset, length).ToArray());
        }

        // Silence final pour déclencher la détection de fin d'énoncé.
        var silence = new byte[16000 * 2];
        for (var offset = 0; offset < silence.Length && !recognized.Task.IsCompleted; offset += 640)
        {
            vosk.PushAudio(silence.AsSpan(offset, 640).ToArray());
        }

        var completed = await Task.WhenAny(recognized.Task, Task.Delay(timeout ?? TimeSpan.FromSeconds(30)));
        Assert.Same(recognized.Task, completed);
        return await recognized.Task;
    }

    [Fact]
    public async Task PiperFrenchThenVoskFrench_RecognizesSpeechOnPersistentProcess()
    {
        if (!ToolsAvailable)
        {
            return; // outils locaux absents : test ignoré
        }

        using var piper = new PiperTextToSpeech(PiperExe!, PiperVoice!, NullLogger.Instance);

        // Phrase 1 via le rééchantillonneur en FLUX (comme en production).
        var resampler1 = new StreamingPcmResampler(piper.SampleRate, 16000);
        var bytes1 = new List<byte>();
        await piper.SynthesizeAsync(FrenchSentence, chunk => bytes1.AddRange(resampler1.Process(chunk)));
        Assert.True(bytes1.Count > 16000);

        // Phrase 2 sur le même processus Piper persistant : la durée doit rester cohérente
        // (aucune sortie perdue ni dupliquée entre deux phrases).
        var resampler2 = new StreamingPcmResampler(piper.SampleRate, 16000);
        var bytes2 = new List<byte>();
        await piper.SynthesizeAsync(FrenchSentence, chunk => bytes2.AddRange(resampler2.Process(chunk)));
        Assert.InRange(bytes2.Count, bytes1.Count * 0.9, bytes1.Count * 1.1);

        var text = await RecognizeAsync(VoskModel!, bytes2.ToArray());
        Assert.Contains("assistant", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PiperEnglishThenVoskEnglish_RecognizesSpeech()
    {
        if (!ToolsAvailable)
        {
            return; // outils locaux absents : test ignoré
        }

        var pcm = await Synthesize16kAsync(PiperExe!, PiperEnglishVoice!, EnglishSentence);
        var text = await RecognizeAsync(VoskEnglishModel!, pcm);

        Assert.Contains("alarm", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LanguageChoiceWords_AreRecognizedByBothModels()
    {
        if (!ToolsAvailable)
        {
            return; // outils locaux absents : test ignoré
        }

        // « français » prononcé en français, reconnu par le modèle français.
        var frAudio = await Synthesize16kAsync(PiperExe!, PiperVoice!, "français");
        var frText = await RecognizeAsync(VoskModel!, frAudio);
        Assert.True(LanguageSelection.TryDetect(frText, out var frLanguage), $"Choix français non détecté dans : {frText}");
        Assert.Equal("fr", frLanguage);

        // « English » prononcé en anglais, reconnu par le modèle anglais.
        var enAudio = await Synthesize16kAsync(PiperExe!, PiperEnglishVoice!, "English");
        var enText = await RecognizeAsync(VoskEnglishModel!, enAudio);
        Assert.True(LanguageSelection.TryDetect(enText, out var enLanguage), $"Choix anglais non détecté dans : {enText}");
        Assert.Equal("en", enLanguage);
    }
}
