using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Synthèse vocale locale hors ligne avec Piper (rhasspy/piper, modèles ONNX + espeak-ng).
/// Le processus Piper est conservé entre les phrases : le modèle de voix (chargement coûteux,
/// plusieurs secondes) n'est plus rechargé à chaque interaction. Les fragments PCM sont
/// transmis au fil de l'eau, au taux d'échantillonnage natif du modèle.
/// </summary>
public sealed class PiperTextToSpeech : ITextToSpeech
{
    private const int MaxSynthesisSeconds = 120;

    /// <summary>Marqueur écrit par Piper sur stderr à la fin de chaque phrase.</summary>
    private const string EndOfUtteranceMarker = "Real-time factor";

    private readonly string _exePath;
    private readonly string _voicePath;
    private readonly string _workingDirectory;
    private readonly int _modelSampleRate;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly object _processLock = new();
    private Process? _process;
    private Task? _readerTask;
    private Task? _stderrTask;
    private volatile Action<byte[]>? _chunkConsumer;
    private long _completedUtterances;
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

    /// <inheritdoc />
    public async Task SynthesizeAsync(string text, Action<byte[]> onPcmChunk, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onPcmChunk);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            var process = EnsureProcess();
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

            _logger.LogDebug("Piper : synthèse terminée pour {TextLength} caractères.", text.Length);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        lock (_processLock)
        {
            try
            {
                if (_process is { HasExited: false })
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Erreur mineure lors de l'arrêt du processus Piper.");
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
    private async Task WaitForCompletionAsync(Process process, long targetCompletion, CancellationToken cancellationToken)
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
                _logger.LogWarning("Piper : délai maximal de {Seconds} s atteint, fin de la synthèse forcée.", MaxSynthesisSeconds);
                return;
            }
        }
    }
    private Process EnsureProcess()
    {
        lock (_processLock)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            if (_process is { HasExited: false })
            {
                return _process;
            }

            _process?.Dispose();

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

            _logger.LogInformation(
                "Processus Piper démarré (voix {Voice}, {SampleRate} Hz, PID {Pid}).",
                Path.GetFileName(_voicePath),
                _modelSampleRate,
                process.Id);
            return process;
        }
    }

    private async Task ReadDiagnosticsAsync(Process process)
    {
        try
        {
            string? line;
            while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                _logger.LogTrace("Piper : {Line}", line);
                if (line.Contains(EndOfUtteranceMarker, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _completedUtterances);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Lecture de la sortie de diagnostic Piper interrompue.");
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
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Lecture de la sortie Piper interrompue.");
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
