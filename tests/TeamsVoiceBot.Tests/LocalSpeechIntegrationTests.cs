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
    private const string Sentence = "Bonjour, je suis l'assistant Actis.";

    private static readonly string ToolsRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools"));

    private static string? PiperExe => Path.Combine(ToolsRoot, "piper", "piper.exe");

    // Voix fr_FR-tom-medium : compatible avec le binaire Piper Windows 2023.11.14-2
    // (la voix siwis échoue avec ce binaire : phonèmes multi-points de code).
    private static string? PiperVoice => Path.Combine(ToolsRoot, "voices", "fr_FR-tom-medium.onnx");

    private static string? VoskModel => Path.Combine(ToolsRoot, "vosk", "vosk-model-small-fr-0.22");

    private static bool ToolsAvailable =>
        File.Exists(PiperExe) && File.Exists(PiperVoice) && Directory.Exists(VoskModel);

    private static async Task<byte[]> CollectStreamedAsync(PiperTextToSpeech piper, string text)
    {
        var resampler = new StreamingPcmResampler(piper.SampleRate, 16000);
        var pcm = new List<byte>();
        await piper.SynthesizeAsync(text, chunk => pcm.AddRange(resampler.Process(chunk)));
        return pcm.ToArray();
    }

    [Fact]
    public async Task PiperThenVosk_RecognizesSpeech()
    {
        if (!ToolsAvailable)
        {
            return; // outils locaux absents : test ignoré
        }

        using var piper = new PiperTextToSpeech(PiperExe!, PiperVoice!, NullLogger.Instance);

        // Utterance 1, via le rééchantillonneur en FLUX (comme en production).
        var pcm1 = await CollectStreamedAsync(piper, Sentence);
        Assert.True(pcm1.Length > 16000, $"Audio synthétisé trop court : {pcm1.Length} octets.");

        // Utterance 2 : même phrase, même processus Piper persistant.
        // Une longueur identique prouve qu'aucune sortie n'est perdue ni dupliquée entre deux phrases.
        var pcm2 = await CollectStreamedAsync(piper, Sentence);
        Assert.InRange(pcm2.Length, pcm1.Length * 0.9, pcm1.Length * 1.1);

        using var vosk = new VoskSpeechToText(VoskModel!, NullLogger.Instance);
        vosk.Start();

        var recognized = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        vosk.UtteranceRecognized += text => recognized.TrySetResult(text);

        // La seconde phrase est celle testée : c'est elle qui pourrait être corrompue par le flux persistant.
        for (var offset = 0; offset < pcm2.Length; offset += 640)
        {
            var length = Math.Min(640, pcm2.Length - offset);
            vosk.PushAudio(pcm2.AsSpan(offset, length).ToArray());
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
