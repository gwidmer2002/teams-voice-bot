using System.Timers;
using Microsoft.Graph.Communications.Common.Telemetry;
using TeamsVoiceBot.Util;
using Timer = System.Timers.Timer;

namespace TeamsVoiceBot.Bot;

/// <summary>
/// Base des gestionnaires devant périodiquement maintenir l'appel en vie (KeepAlive).
/// </summary>
public abstract class HeartbeatHandler : IDisposable
{
    private readonly Timer _heartbeatTimer;
    private readonly IGraphLogger _graphLogger;
    private int _disposed;

    protected HeartbeatHandler(TimeSpan frequency, IGraphLogger? graphLogger)
    {
        _graphLogger = graphLogger ?? throw new ArgumentNullException(nameof(graphLogger));
        _heartbeatTimer = new Timer(frequency.TotalMilliseconds)
        {
            Enabled = true,
            AutoReset = true,
        };
        _heartbeatTimer.Elapsed += HeartbeatDetected;
    }

    protected IGraphLogger GraphLogger => _graphLogger;

    /// <summary>Action exécutée à chaque battement (ex. KeepAliveAsync de l'appel).</summary>
    protected abstract Task HeartbeatAsync(ElapsedEventArgs args);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        if (disposing)
        {
            _heartbeatTimer.Elapsed -= HeartbeatDetected;
            _heartbeatTimer.Stop();
            _heartbeatTimer.Dispose();
        }
    }

    private void HeartbeatDetected(object? sender, ElapsedEventArgs args)
    {
        var taskName = $"{GetType().FullName}.{nameof(HeartbeatAsync)}(args)";
        _graphLogger.Verbose("Démarrage de la tâche : " + taskName);
        _ = Task.Run(() => HeartbeatAsync(args)).ForgetAndLogExceptionAsync(_graphLogger, taskName);
    }
}
