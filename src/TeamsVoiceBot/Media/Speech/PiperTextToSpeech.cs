using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Synthèse vocale locale hors ligne avec Piper (rhasspy/piper, modèles ONNX + espeak-ng).
/// Le processus Piper est PARTAGÉ par toutes les instances du bot : le modèle de voix
/// (chargement coûteux, plusieurs secondes) n'est chargé qu'une fois par processus serveur.
/// Les fragments PCM sont transmis au fil de l'eau, au taux natif du modèle.
/// </summary>
public sealed class PiperTextToSpeech : ITextToSpeech
{
    private const int MaxSynthesisSeconds = 120;

    /// <summary>Marqueur écrit par Piper sur stderr à la fin de chaque phrase.</summary>
    private const string EndOfUtteranceMarker = "Real-time factor";

    // --- Ressources partagées (une seule instance native Piper par configuration voix) ---
    private static readonly object SharedLock = new();
    private static readonly SemaphoreSlim SharedGate = new(1, 1);
    private static Process? _sharedProcess;
    private static Task? _readerTask;
    private static Task? _stderrTask;
    private static long _completedUtterances;
    private static volatile Action<byte[]>? _chunkConsumer;
    private static string? _sharedProcessKey;

    // --- Configuration de l'instance ---
    private readonly string _exePath;
    private readonly string _voicePath;
    private readonly string _workingDirectory;
    private readonly int _modelSampleRate;
    private readonly ILogger _logger;
    private int _disposed;

    public PiperTextToSpeech(string exePath, string voicePath, ILogger logger)
    {
        _exePath = exePath;
        _voicePath = voicePath;
        _workingDirectory = Path.GetDirectoryName(Path.GetFullPath(exePath)) ?? ".";
        _logger = logger;
        _modelSampleRate = ReadSampleRate(voicePath, logger);
    }

    /// <inheritdoc />
    public int SampleRate => _modelSampleRate;

    /// <summary>
    /// Préchauffe le moteur : démarre le processus partagé et charge le modèle de voix
    /// (quelques secondes) pendant le démarrage du bot plutôt qu'au premier appel.
    /// </summary>
    public static async Task WarmUpAsync(string exePath, string voicePath, ILogger logger, CancellationToken cancellationToken = default)
    {
        using var piper = new PiperTextToSpeech(exePath, voicePath, logger);
        await piper.SynthesizeAsync("Bonjour.", _ => { }, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Moteur vocal Piper préchauffé.");
    }

    /// <summary>Arrête le processus Piper partagé (à l'arrêt de l'application).</summary>
    public static void ShutdownShared()
    {
        lock (SharedLock)
        {
            try
            {
                if (_sharedProcess is { HasExited: false })
                {
                    _sharedProcess.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Arrêt best-effort.
            }

            _sharedProcess?.Dispose();
            _sharedProcess = null;
            _sharedProcessKey = null;
        }
    }

    /// <inheritdoc />
    public async Task SynthesizeAsync(string text, Action<byte[]> onPcmChunk, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onPcmChunk);

        await SharedGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            var process = EnsureSharedProcess();
            var targetCompletion = Interlocked.Read(ref _completedUtterances) + 1;
            _chunkConsumer = onPcmChunk;

            try
            {
                await process.StandardInput.WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);

                await WaitForCompletionAsync(process, targetCompletion, cancellationToken).ConfigureAwait(false);

                // Laisse les derniers octets de stdout arriver avant de couper le consommateur.
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _chunkConsumer = null;
            }

            _logger.LogTrace("Piper : synthèse terminée pour {TextLength} caractères.", text.Length);
        }
        finally
        {
            SharedGate.Release();
        }
    }

    /// <summary>Le processus partagé survit à l'instance : rien à libérer ici.</summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
    }

    /// <summary>
    /// Attend la fin de la phrase en cours : Piper écrit « Real-time factor » sur stderr
    /// après avoir produit tout l'audio d'une ligne. Marqueur déterministe, contrairement à une
    /// détection par silence de sortie qui peut tronquer l'audio sur une machine très chargée.
    /// </summary>
    private static async Task WaitForCompletionAsync(Process process, long targetCompletion, CancellationToken cancellationToken)
    {
        var start = DateTime.UtcNow;
        while (true)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);

            if (Interlocked.Read(ref _completedUtterances) >= targetCompletion)
            {
                return;
            }

            if (process.HasExited)
            {
                throw new InvalidOperationException($"Le processus Piper s'est arrêté prématurément (code {process.ExitCode}).");
            }

            if ((DateTime.UtcNow - start).TotalSeconds > MaxSynthesisSeconds)
            {
                return;
            }
        }
    }

    private Process EnsureSharedProcess()
    {
        lock (SharedLock)
        {
            var key = $"{_exePath}|{_voicePath}";
            if (_sharedProcess is { HasExited: false } && _sharedProcessKey == key)
            {
                return _sharedProcess;
            }

            _sharedProcess?.Dispose();
            _sharedProcessKey = key;
            Interlocked.Exchange(ref _completedUtterances, 0);

            var startInfo = new ProcessStartInfo
            {
                FileName = _exePath,
                WorkingDirectory = _workingDirectory,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                // Piper attend de l'UTF-8 : sans cela, les accents français sont encodés dans la page de code OEM.
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            };
            startInfo.ArgumentList.Add("--model");
            startInfo.ArgumentList.Add(_voicePath);
            startInfo.ArgumentList.Add("--output-raw");

            var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Impossible de démarrer Piper : {_exePath}");

            _sharedProcess = process;
            _readerTask = Task.Run(() => ReadOutputAsync(process));
            _stderrTask = Task.Run(() => ReadDiagnosticsAsync(process));

            _logger.LogInformation(
                "Processus Piper démarré (voix {Voice}, {SampleRate} Hz, PID {Pid}).",
                Path.GetFileName(_voicePath),
                _modelSampleRate,
                process.Id);
            return process;
        }
    }

    private static async Task ReadDiagnosticsAsync(Process process)
    {
        try
        {
            string? line;
            while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                if (line.Contains(EndOfUtteranceMarker, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _completedUtterances);
                }
            }
        }
        catch
        {
            // Processus arrêté : rien à journaliser.
        }
    }

    private static async Task ReadOutputAsync(Process process)
    {
        var buffer = new byte[4096];
        try
        {
            var stream = process.StandardOutput.BaseStream;
            while (true)
            {
                var read = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                _chunkConsumer?.Invoke(buffer.AsSpan(0, read).ToArray());
            }
        }
        catch
        {
            // Processus arrêté : l'erreur remonte via WaitForCompletionAsync (HasExited).
        }
    }

    private static int ReadSampleRate(string voicePath, ILogger logger)
    {
        var configPath = voicePath + ".json";
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(configPath));
            if (document.RootElement.TryGetProperty("audio", out var audio) &&
                audio.TryGetProperty("sample_rate", out var sampleRate) &&
                sampleRate.TryGetInt32(out var rate) && rate > 0)
            {
                return rate;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Impossible de lire le taux d'échantillonnage de la voix Piper ({ConfigPath}) : 22 050 Hz utilisé par défaut.", configPath);
        }

        return 22050;
    }
}
