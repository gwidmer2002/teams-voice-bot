using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using TeamsVoiceBot.Bot;
using TeamsVoiceBot.Models;
using TeamsVoiceBot.Security;

namespace TeamsVoiceBot.Controllers;

/// <summary>
/// Points de terminaison d'administration permettant de piloter le bot :
/// rejoindre une réunion, lister les appels actifs, mettre fin à un appel.
/// Protégés par l'en-tête X-Api-Key si AdminApiKey est configurée.
/// </summary>
[ApiController]
[Route("api/calls")]
[ServiceFilter(typeof(ApiKeyAuthFilter))]
public sealed class CallsController : ControllerBase
{
    private readonly ILogger<CallsController> _logger;
    private readonly AppSettings _settings;
    private readonly IBotService _botService;

    public CallsController(ILogger<CallsController> logger, AppSettings settings, IBotService botService)
    {
        _logger = logger;
        _settings = settings;
        _botService = botService;
    }

    /// <summary>
    /// Fait rejoindre une réunion Teams au bot.
    /// Alias de compatibilité avec l'exemple EchoBot : POST /joinCall.
    /// </summary>
    [HttpPost]
    [HttpPost("/joinCall")]
    public async Task<IActionResult> JoinCallAsync([FromBody] JoinCallBody joinCallBody)
    {
        if (joinCallBody == null || string.IsNullOrWhiteSpace(joinCallBody.JoinUrl))
        {
            return BadRequest(new { error = "Le champ joinUrl est obligatoire." });
        }

        try
        {
            _logger.LogInformation("Demande de participation à une réunion Teams.");
            var call = await _botService.JoinCallAsync(joinCallBody).ConfigureAwait(false);

            return Ok(new
            {
                callId = call.Id,
                scenarioId = call.ScenarioId,
                threadId = call.Resource.ChatInfo?.ThreadId,
                port = _settings.BotInstanceExternalPort.ToString(CultureInfo.InvariantCulture),
            });
        }
        catch (MeetingAlreadyJoinedException ex)
        {
            return Conflict(new { error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "Requête de participation invalide.");
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Échec de la participation à la réunion.");
            return Problem(
                title: "Impossible de rejoindre la réunion.",
                detail: ex.Message,
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>Met fin à un appel (identifiant d'appel retourné par POST /api/calls, ou thread Id).</summary>
    [HttpDelete("{id}")]
    public async Task<IActionResult> EndCallAsync([FromRoute] string id)
    {
        try
        {
            _logger.LogInformation("Demande de fin d'appel pour {Id}.", id);
            await _botService.EndCallByThreadIdAsync(id).ConfigureAwait(false);
            return NoContent();
        }
        catch (ArgumentException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Échec de la fin de l'appel {Id}.", id);
            return Problem(
                title: "Impossible de mettre fin à l'appel.",
                detail: ex.Message,
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>Liste les appels en cours.</summary>
    [HttpGet]
    public IActionResult GetActiveCalls()
    {
        var calls = _botService.CallHandlers.Values
            .Select(handler => new
            {
                callId = handler.Call.Id,
                threadId = handler.Call.Resource?.ChatInfo?.ThreadId,
                state = handler.Call.Resource?.State?.ToString(),
                participants = handler.BotMediaStream.Participants.Count,
            })
            .ToList();

        return Ok(calls);
    }
}
