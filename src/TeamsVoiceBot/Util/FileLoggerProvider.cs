using System.Text;

namespace TeamsVoiceBot.Util;

/// <summary>
/// Journal fichier simple (un fichier par jour, UTF-8) pour le service Windows :
/// l'Observateur d'événements ne reçoit pas toujours les messages Information de l'application.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _directory;
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private DateOnly _currentDay;

    public FileLoggerProvider(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Chemin du journal du jour.</summary>
    public string CurrentLogFile => Path.Combine(_directory, $"bot-{DateTime.Now:yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName)
    {
        return new FileLogger(this, categoryName);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    internal void Write(string line)
    {
        try
        {
            lock (_gate)
            {
                var today = DateOnly.FromDateTime(DateTime.Now);
                if (_writer == null || _currentDay != today)
                {
                    _writer?.Dispose();
                    _currentDay = today;
                    _writer = new StreamWriter(
                        Path.Combine(_directory, $"bot-{today:yyyyMMdd}.log"),
                        append: true,
                        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                    {
                        AutoFlush = true,
                    };
                }

                _writer.WriteLine(line);
            }
        }
        catch
        {
            // Le journal fichier ne doit jamais faire échouer l'application.
        }
    }

    private sealed class FileLogger : ILogger
    {
        private readonly FileLoggerProvider _provider;
        private readonly string _category;

        public FileLogger(FileLoggerProvider provider, string category)
        {
            _provider = provider;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var builder = new StringBuilder();
            builder.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                .Append(" [").Append(LevelShort(logLevel)).Append("] ")
                .Append(_category).Append(" : ")
                .Append(formatter(state, exception));

            if (exception != null)
            {
                builder.AppendLine().Append(exception);
            }

            _provider.Write(builder.ToString());
        }

        private static string LevelShort(LogLevel level) => level switch
        {
            LogLevel.Trace => "TRC",
            LogLevel.Debug => "DBG",
            LogLevel.Information => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => "???",
        };
    }
}
