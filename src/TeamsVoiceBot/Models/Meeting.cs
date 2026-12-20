using System.Runtime.Serialization;

namespace TeamsVoiceBot.Models;

/// <summary>
/// Contexte encodé dans l'URL longue de participation à une réunion Teams.
/// </summary>
[DataContract]
public sealed class Meeting
{
    /// <summary>Tenant ID de la réunion.</summary>
    [DataMember]
    public string Tid { get; set; } = string.Empty;

    /// <summary>Object ID Microsoft Entra de l'organisateur.</summary>
    [DataMember]
    public string Oid { get; set; } = string.Empty;

    /// <summary>Identifiant du message d'invitation.</summary>
    [DataMember]
    public string MessageId { get; set; } = string.Empty;
}
