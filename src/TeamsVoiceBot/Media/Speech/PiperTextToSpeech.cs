using System.Diagnostics;
using System.Text;
using System.Text.Json;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Media.Speech;

/// <summary>
/// Synthèse vocale locale hors ligne avec Piper (rhasspy/piper, modèles ONNX + espeak-ng).
/// Le processus Piper est conservé entre les phrases : le modèle de voix (chargement coûteux,
/// plusieurs secondes) n'est plus rechargé à chaque interaction.
/// La sortie PCM du modèle (souvent 22 050 Hz) est rééchantillonnée à 16 kHz pour Teams.
/// </summary>
public sealed class PiperTextToSpeech : ITextToSpeech
{
    private const int TargetSampleRate = 16000;

    private const int MaxSynthesisSeconds = 120;
    private const int DefaultQuietMs = 500;

    private readonly string _exePath;
    private readonly string _voicePath;
    private readonly string _workingDirectory;
    private readonly int _modelSampleRate;
    private readonly ILogger _logger;
    private readonly int _endOfUtteranceQuietMs;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly object _processLock = new();
    private Process? _process;
    private Task? _readerTask;
    private Task? _stderrTask;
    private volatile Action<byte[]>? _chunkConsumer;
    private long _lastOutputTicks;
    private int _disposed;

    /// <param name="endOfUtteranceQuietMs">
    /// Silence de sortie (ms) marquant la fin de phrase. Piper n'émet pas de marqueur de fin :
    /// une valeur trop basse peut tronquer la fin d'une phrase sur une machine très chargée.
    /// </param>
    public PiperTextToSpeech(string exePath, string voicePath, ILogger logger, int endOfUtteranceQuietMs = DefaultQuietMs)
    {
        _exePath = exePath;
        _voicePath = voicePath;
        _workingDirectory = Path.GetDirectoryName(Path.GetFullPath(exePath)) ?? ".";
        _logger = logger;
        _endOfUtteranceQuietMs = Math.Max(100, endOfUtteranceQuietMs);
        _modelSampleRate = ReadSampleRate(voicePath, logger);
    }

    public async Task<byte[]> SynthesizePcm16kAsync(string text, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return [];
            }

            var process = EnsureProcess();
            using var rawOutput = new MemoryStream();

            // Attend la fin d'une éventuelle sortie résiduelle de la phrase précédente.
            await WaitForQuietAsync(process, requireOutput: false, cancellationToken).ConfigureAwait(false);

            Interlocked.Exchange(ref _lastOutputTicks, 0);
            _chunkConsumer = chunk => rawOutput.Write(chunk);

            try
            {
                await process.StandardInput.WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);

                // Piper n'émet pas de marqueur de fin : la fin de phrase est détectée par un silence de sortie.
                await WaitForQuietAsync(process, requireOutput: true, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _chunkConsumer = null;
            }

            var pcm = PcmResampler.Resample16BitMono(rawOutput.ToArray(), _modelSampleRate, TargetSampleRate);
            _logger.LogDebug(
                "Piper : {TextLength} caractères synthétisés, {Seconds:N1} s d'audio à 16 kHz.",
                text.Length,
                pcm.Length / 2.0 / TargetSampleRate);
            return pcm;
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
    /// Attend qu'aucun octet n'ait été produit pendant la fenêtre de silence configurée.
    /// Avec <paramref name="requireOutput"/>=true, attend au moins une sortie avant de conclure.
    /// </summary>
    private async Task WaitForQuietAsync(Process process, bool requireOutput, CancellationToken cancellationToken)
    {
        var quietTicks = _endOfUtteranceQuietMs * TimeSpan.TicksPerMillisecond;
        var start = DateTime.UtcNow;
        var started = false;

        while (true)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);

            if (process.HasExited)
            {
                throw new InvalidOperationException($"Le processus Piper s'est arrêté prématurément (code {process.ExitCode}).");
            }

            var lastTicks = Interlocked.Read(ref _lastOutputTicks);
            if (lastTicks != 0)
            {
                started = true;
            }

            if (started && DateTime.UtcNow.Ticks - lastTicks > quietTicks)
            {
                return;
            }

            if ((DateTime.UtcNow - start).TotalSeconds > MaxSynthesisSeconds)
            {
                _logger.LogWarning("Piper : délai maximal de {Seconds} s atteint, fin de la synthèse forcée.", MaxSynthesisSeconds);
                return;
            }

            if (!requireOutput && !started && (DateTime.UtcNow - start).TotalMilliseconds > _endOfUtteranceQuietMs)
            {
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
            _lastOutputTicks = 0;
            _readerTask = Task.Run(() => ReadOutputAsync(process));
            _stderrTask = Task.Run(async () =>
            {
                try
                {
                    var stderr = await process.StandardError.ReadToEndAsync().ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(stderr))
                    {
                        _logger.LogWarning("Piper (stderr) : {Stderr}", stderr.Trim());
                    }
                }
                catch
                {
                    // Processus arrêté : rien à journaliser.
                }
            });

            _logger.LogInformation("Processus Piper démarré (voix {Voice}, {SampleRate} Hz, PID {Pid}).", Path.GetFileName(_voicePath), _modelSampleRate, process.Id);
            return process;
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

                // Marque la sortie AVANT de la transmettre : le consommateur peut la traiter lentement.
                Interlocked.Exchange(ref _lastOutputTicks, DateTime.UtcNow.Ticks);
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
