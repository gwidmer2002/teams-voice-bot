using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Synthèse vocale locale hors ligne avec Piper (rhasspy/piper, modèles ONNX + espeak-ng).
/// Un processus Piper persistant est partagé par voix (configuration exe + modèle) : le modèle de voix
/// (chargement coûteux, plusieurs secondes) n'est chargé qu'une fois par processus serveur et par langue.
/// Les fragments PCM sont transmis au fil de l'eau, au taux natif du modèle.
/// </summary>
public sealed class PiperTextToSpeech : ITextToSpeech
{
    private static readonly ConcurrentDictionary<string, SharedPiperPipeline> Pipelines = new();

    private readonly SharedPiperPipeline _pipeline;
    private readonly int _modelSampleRate;
    private readonly ILogger _logger;
    private int _disposed;

    public PiperTextToSpeech(string exePath, string voicePath, ILogger logger)
    {
        _logger = logger;
        _modelSampleRate = ReadSampleRate(voicePath, logger);
        var key = $"{Path.GetFullPath(exePath)}|{Path.GetFullPath(voicePath)}";
        _pipeline = Pipelines.GetOrAdd(key, _ => new SharedPiperPipeline(exePath, voicePath));
    }

    /// <inheritdoc />
    public int SampleRate => _modelSampleRate;

    /// <summary>
    /// Préchauffe une voix : démarre le processus Piper partagé et charge le modèle de voix
    /// (quelques secondes) pendant le démarrage du bot plutôt qu'au premier appel.
    /// </summary>
    public static async Task WarmUpAsync(string exePath, string voicePath, ILogger logger, CancellationToken cancellationToken = default)
    {
        using var piper = new PiperTextToSpeech(exePath, voicePath, logger);
        await piper.SynthesizeAsync("Bonjour.", _ => { }, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Moteur vocal Piper préchauffé ({Voice}).", Path.GetFileName(voicePath));
    }

    /// <summary>Arrête tous les processus Piper partagés (à l'arrêt de l'application).</summary>
    public static void ShutdownShared()
    {
        foreach (var pipeline in Pipelines.Values)
        {
            pipeline.Shutdown();
        }

        Pipelines.Clear();
    }

    /// <inheritdoc />
    public async Task SynthesizeAsync(string text, Action<byte[]> onPcmChunk, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onPcmChunk);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _pipeline.SynthesizeAsync(text, onPcmChunk, _logger, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Le processus partagé survit à l'instance : rien à libérer ici.</summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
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

    /// <summary>
    /// Processus Piper persistant pour une voix donnée : sérialise les synthèses et lit la sortie
    /// au fil de l'eau jusqu'au marqueur de fin de phrase écrit par Piper sur stderr.
    /// </summary>
    private sealed class SharedPiperPipeline
    {
        private const int MaxSynthesisSeconds = 120;

        /// <summary>Marqueur écrit par Piper sur stderr à la fin de chaque phrase.</summary>
        private const string EndOfUtteranceMarker = "Real-time factor";

        private readonly string _exePath;
        private readonly string _voicePath;
        private readonly string _workingDirectory;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly object _processLock = new();

        private Process? _process;
        private Task? _readerTask;
        private Task? _stderrTask;
        private volatile Action<byte[]>? _chunkConsumer;
        private long _completedUtterances;

        public SharedPiperPipeline(string exePath, string voicePath)
        {
            _exePath = exePath;
            _voicePath = voicePath;
            _workingDirectory = Path.GetDirectoryName(Path.GetFullPath(exePath)) ?? ".";
        }

        public async Task SynthesizeAsync(string text, Action<byte[]> onPcmChunk, ILogger logger, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var process = EnsureProcess(logger);
                var targetCompletion = Interlocked.Read(ref _completedUtterances) + 1;
                _chunkConsumer = onPcmChunk;

                try
                {
                    await process.StandardInput.WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
                    await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);

                    await WaitForCompletionAsync(process, targetCompletion, logger, cancellationToken).ConfigureAwait(false);

                    // Laisse les derniers octets de stdout arriver avant de couper le consommateur.
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _chunkConsumer = null;
                }

                logger.LogTrace("Piper : synthèse terminée pour {TextLength} caractères ({Voice}).", text.Length, Path.GetFileName(_voicePath));
            }
            finally
            {
                _gate.Release();
            }
        }

        public void Shutdown()
        {
            lock (_processLock)
            {
                try
                {
                    if (_process is { HasExited: false })
                    {
                        _process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Arrêt best-effort.
                }

                _process?.Dispose();
                _process = null;
            }
        }

        /// <summary>
        /// Attend la fin de la phrase en cours : Piper écrit « Real-time factor » sur stderr
        /// après avoir produit tout l'audio d'une ligne. Marqueur déterministe, contrairement à une
        /// détection par silence de sortie qui peut tronquer l'audio sur une machine très chargée.
        /// </summary>
        private async Task WaitForCompletionAsync(Process process, long targetCompletion, ILogger logger, CancellationToken cancellationToken)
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
                    logger.LogWarning("Piper : délai maximal de {Seconds} s atteint, fin de la synthèse forcée.", MaxSynthesisSeconds);
                    return;
                }
            }
        }

        private Process EnsureProcess(ILogger logger)
        {
            lock (_processLock)
            {
                if (_process is { HasExited: false })
                {
                    return _process;
                }

                _process?.Dispose();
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

                _process = process;
                _readerTask = Task.Run(() => ReadOutputAsync(process));
                _stderrTask = Task.Run(() => ReadDiagnosticsAsync(process));

                logger.LogInformation(
                    "Processus Piper démarré (voix {Voice}, PID {Pid}).",
                    Path.GetFileName(_voicePath),
                    process.Id);
                return process;
            }
        }

        /// <summary>Lit stderr de Piper ligne par ligne et compte les fins de phrase.</summary>
        private async Task ReadDiagnosticsAsync(Process process)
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

        private async Task ReadOutputAsync(Process process)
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
    }
}
