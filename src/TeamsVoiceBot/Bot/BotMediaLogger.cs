using MediaLogLevel = Microsoft.Skype.Bots.Media.LogLevel;

namespace TeamsVoiceBot.Bot;

/// <summary>Adapte le journal du Media Platform vers ILogger.</summary>
public sealed class BotMediaLogger : IBotMediaLogger
{
    private readonly ILogger _logger;

    public BotMediaLogger(ILogger<BotMediaLogger> logger)
    {
        _logger = logger;
    }

    public void WriteLog(MediaLogLevel level, string logStatement)
    {
        var logLevel = level switch
        {
            MediaLogLevel.Error => LogLevel.Error,
            MediaLogLevel.Warning => LogLevel.Warning,
            MediaLogLevel.Information => LogLevel.Information,
            _ => LogLevel.Trace,
        };

        _logger.Log(logLevel, "{MediaPlatformLog}", logStatement);
    }
}
