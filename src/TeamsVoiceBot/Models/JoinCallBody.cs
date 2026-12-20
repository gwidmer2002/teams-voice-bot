namespace TeamsVoiceBot.Models;

/// <summary>
/// Corps de la requête POST /api/calls permettant de faire rejoindre une réunion Teams au bot.
/// </summary>
public sealed class JoinCallBody
{
    /// <summary>URL de participation à la réunion Teams (URL longue ou courte "https://.../meet/..." ).</summary>
    public string JoinUrl { get; set; } = string.Empty;

    /// <summary>
    /// Tenant ID de la réunion. Obligatoire pour les URL courtes (/meet/&lt;id&gt;), qui ne contiennent
    /// pas l'organisateur ; facultatif pour les URL longues.
    /// </summary>
    public string? TenantId { get; set; }

    /// <summary>
    /// Nom affiché. Si renseigné, le bot rejoint en tant qu'invité anonyme avec ce nom (il peut être
    /// placé dans le lobby tant que l'accès n'est pas autorisé).
    /// </summary>
    public string? DisplayName { get; set; }
}
