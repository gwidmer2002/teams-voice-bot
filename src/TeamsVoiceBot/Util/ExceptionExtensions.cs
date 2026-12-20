using System.Runtime.CompilerServices;
using Microsoft.Graph.Communications.Common.Telemetry;

namespace TeamsVoiceBot.Util;

/// <summary>
/// Extensions de gestion d'exceptions pour les tâches « fire and forget ».
/// </summary>
public static class ExceptionExtensions
{
    /// <summary>
    /// Exécute une tâche en arrière-plan et journalise toute exception sans la propager.
    /// </summary>
    public static async Task ForgetAndLogExceptionAsync(
        this Task task,
        IGraphLogger? logger,
        string description = "",
        [CallerMemberName] string memberName = "",
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0)
    {
        try
        {
            await task.ConfigureAwait(false);
            logger?.Verbose(
                $"Tâche terminée avec succès : {description}",
                memberName: memberName,
                filePath: filePath,
                lineNumber: lineNumber);
        }
        catch (Exception exception)
        {
            logger?.Error(
                exception,
                $"Exception dans la tâche : {description}",
                memberName: memberName,
                filePath: filePath,
                lineNumber: lineNumber);
        }
    }
}
