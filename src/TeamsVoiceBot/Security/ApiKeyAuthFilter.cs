using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace TeamsVoiceBot.Security;

/// <summary>
/// Protège les points de terminaison d'administration (/api/calls) par une clé API partagée
/// (en-tête X-Api-Key) lorsque AdminApiKey est configurée.
/// </summary>
public sealed class ApiKeyAuthFilter : IAsyncActionFilter
{
    /// <summary>Nom de l'en-tête HTTP contenant la clé.</summary>
    public const string HeaderName = "X-Api-Key";

    private readonly AppSettings _settings;

    public ApiKeyAuthFilter(AppSettings settings)
    {
        _settings = settings;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (string.IsNullOrWhiteSpace(_settings.AdminApiKey))
        {
            // Aucune clé configurée : accès autorisé (un avertissement est journalisé au démarrage).
            await next().ConfigureAwait(false);
            return;
        }

        var provided = context.HttpContext.Request.Headers[HeaderName].ToString();
        if (string.IsNullOrEmpty(provided) || !FixedTimeEquals(provided, _settings.AdminApiKey!))
        {
            context.Result = new UnauthorizedObjectResult(new
            {
                error = $"Clé API manquante ou invalide (en-tête {HeaderName}).",
            });
            return;
        }

        await next().ConfigureAwait(false);
    }

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }
}
