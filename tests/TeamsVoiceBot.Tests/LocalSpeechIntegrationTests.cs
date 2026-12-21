using Microsoft.Extensions.Logging.Abstractions;
using TeamsVoiceBot.Media.Speech;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Tests;

/// <summary>
/// Test de bout en bout des moteurs vocaux locaux (Piper -> Vosk).
/// Ignoré silencieusement si les outils locaux ne sont pas présents (tools/ non versionné).
/// </summary>
public sealed class LocalSpeechIntegrationTests
{
    private static readonly string ToolsRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools"));

    private static string? PiperExe => Path.Combine(ToolsRoot, "piper", "piper.exe");
    // Voix fr_FR-tom-medium : compatible avec le binaire Piper Windows 2023.11.14-2
    // (la voix siwis échoue avec ce binaire : phonèmes multi-points de code).
    private static string? PiperVoice => Path.Combine(ToolsRoot, "voices", "fr_FR-tom-medium.onnx");
    private static string? VoskModel => Path.Combine(ToolsRoot, "vosk", "vosk-model-small-fr-0.22");

    [Fact]
    public async Task PiperThenVosk_RecognizesSpeech()
    {
        if (!File.Exists(PiperExe) || !File.Exists(PiperVoice) || !Directory.Exists(VoskModel))
        {
            return; // outils locaux absents : test ignoré
        }

        const string sentence = "Bonjour, je suis l'assistant Actis.";

        using var piper = new PiperTextToSpeech(PiperExe!, PiperVoice!, NullLogger.Instance, endOfUtteranceQuietMs: 800);
        var chunks = new List<byte>();
        await piper.SynthesizeAsync(sentence, chunk => chunks.AddRange(chunk));
        var pcm = PcmResampler.Resample16BitMono(chunks.ToArray(), piper.SampleRate, 16000);
        Assert.True(pcm.Length > 16000, $"Audio synthétisé trop court : {pcm.Length} octets.");

        // Deuxième synthèse : vérifie que le processus Piper persistant fonctionne plusieurs fois.
        var chunks2 = new List<byte>();
        await piper.SynthesizeAsync("Deuxième phrase de test.", chunk => chunks2.AddRange(chunk));
        Assert.True(chunks2.Count > 1600, $"Deuxième audio synthétisé trop court : {chunks2.Count} octets.");

        using var vosk = new VoskSpeechToText(VoskModel!, NullLogger.Instance);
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
        for (var offset = 0; offset < silence.Length; offset += 640)
        {
            vosk.PushAudio(silence.AsSpan(offset, 640).ToArray());
            if (recognized.Task.IsCompleted)
            {
                break;
            }
        }

        var completed = await Task.WhenAny(recognized.Task, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.Same(recognized.Task, completed);
        var text = await recognized.Task;
        Assert.False(string.IsNullOrWhiteSpace(text));
    }
}
