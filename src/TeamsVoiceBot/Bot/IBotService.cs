using System.Collections.Concurrent;
using Microsoft.Graph.Communications.Calls;
using Microsoft.Graph.Communications.Client;
using TeamsVoiceBot.Models;

namespace TeamsVoiceBot.Bot;

/// <summary>Service central du bot (client Graph Communications et appels en cours).</summary>
public interface IBotService
{
    /// <summary>Gestionnaires d'appels indexés par identifiant d'appel.</summary>
    ConcurrentDictionary<string, CallHandler> CallHandlers { get; }

    /// <summary>Client Graph Communications (null avant Initialize).</summary>
    ICommunicationsClient Client { get; }

    /// <summary>Initialise le client, l'authentification et la plateforme média.</summary>
    void Initialize();

    /// <summary>Fait rejoindre une réunion Teams au bot.</summary>
    Task<ICall> JoinCallAsync(JoinCallBody joinCallBody);

    /// <summary>Met fin à un appel par son identifiant d'appel ou son thread Id.</summary>
    Task EndCallByThreadIdAsync(string callIdOrThreadId);

    /// <summary>Met fin à tous les appels et libère le client.</summary>
    Task Shutdown();
}
