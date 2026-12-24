using System.Reflection;

namespace TeamsVoiceBot.Constants;

/// <summary>
/// Informations de version de l'application (source : propriétés MSBuild du fichier .csproj).
/// </summary>
public static class AppInfo
{
    /// <summary>Version de l'application, au format SemVer (ex. 1.0.0).</summary>
    public static string Version { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        var assembly = typeof(AppInfo).Assembly;
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3)
            ?? "0.0.0";
    }
}
