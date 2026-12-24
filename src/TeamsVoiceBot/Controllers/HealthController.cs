using Microsoft.AspNetCore.Mvc;
using TeamsVoiceBot.Bot;
using TeamsVoiceBot.Constants;

namespace TeamsVoiceBot.Controllers;

/// <summary>Point de terminaison de supervision (non authentifié, sans donnée sensible).</summary>
[ApiController]
[Route("health")]
public sealed class HealthController : ControllerBase
{
    private readonly IBotService _botService;
    private readonly AppSettings _settings;

    public HealthController(IBotService botService, AppSettings settings)
    {
        _botService = botService;
        _settings = settings;
    }

    [HttpGet]
    public IActionResult Get()
    {
        return Ok(new
        {
            status = "ok",
            version = AppInfo.Version,
            mode = _settings.Mode.ToString(),
            activeCalls = _botService.CallHandlers.Count,
            localDev = _settings.UseLocalDevSettings,
            serverTimeUtc = DateTime.UtcNow,
        });
    }
}
