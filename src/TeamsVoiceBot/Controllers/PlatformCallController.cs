using Microsoft.AspNetCore.Mvc;
using Microsoft.Graph.Communications.Client;
using TeamsVoiceBot.Bot;
using TeamsVoiceBot.Constants;
using TeamsVoiceBot.Util;

namespace TeamsVoiceBot.Controllers;

/// <summary>
/// Webhooks appelés par le service de signalisation Graph/Teams.
/// L'authentification (jeton porteur) est assurée par le SDK Graph Communications.
/// </summary>
[ApiController]
[Route(HttpRouteConstants.CallSignalingRoutePrefix)]
public sealed class PlatformCallController : ControllerBase
{
    private readonly ILogger<PlatformCallController> _logger;
    private readonly IBotService _botService;

    public PlatformCallController(ILogger<PlatformCallController> logger, IBotService botService)
    {
        _logger = logger;
        _botService = botService;
    }

    /// <summary>Webhook "calling" : appel entrant vers le bot.</summary>
    [HttpPost]
    [Route(HttpRouteConstants.OnIncomingRequestRoute)]
    public Task<IActionResult> OnIncomingRequestAsync()
    {
        return ProcessNotificationAsync("incoming");
    }

    /// <summary>Notifications d'état des appels en cours (URL de notification du client).</summary>
    [HttpPost]
    [Route(HttpRouteConstants.OnNotificationRequestRoute)]
    public Task<IActionResult> OnNotificationRequestAsync()
    {
        return ProcessNotificationAsync("notification");
    }

    private async Task<IActionResult> ProcessNotificationAsync(string kind)
    {
        try
        {
            var httpRequestMessage = HttpHelpers.ToHttpRequestMessage(Request);
            var response = await _botService.Client.ProcessNotificationAsync(httpRequestMessage).ConfigureAwait(false);
            await CopyResponseAsync(response).ConfigureAwait(false);
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors du traitement d'une notification {Kind}.", kind);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    private async Task CopyResponseAsync(HttpResponseMessage response)
    {
        Response.StatusCode = (int)response.StatusCode;

        foreach (var header in response.Headers)
        {
            if (string.Equals(header.Key, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Response.Headers[header.Key] = header.Value.ToArray();
        }

        if (response.Content == null)
        {
            return;
        }

        foreach (var header in response.Content.Headers)
        {
            if (string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Response.Headers[header.Key] = header.Value.ToArray();
        }

        var body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        if (body.Length > 0)
        {
            await Response.Body.WriteAsync(body).ConfigureAwait(false);
        }
    }
}
