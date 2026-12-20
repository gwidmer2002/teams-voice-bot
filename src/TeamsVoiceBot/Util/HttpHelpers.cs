using Microsoft.AspNetCore.Http;

namespace TeamsVoiceBot.Util;

/// <summary>
/// Convertit une requête ASP.NET Core en <see cref="HttpRequestMessage"/> pour le SDK Graph Communications.
/// </summary>
public static class HttpHelpers
{
    public static HttpRequestMessage ToHttpRequestMessage(this HttpRequest request)
    {
        var message = new HttpRequestMessage
        {
            Method = new HttpMethod(request.Method),
            RequestUri = new UriBuilder
            {
                Scheme = request.Scheme,
                Host = request.Host.Host,
                Port = request.Host.Port ?? -1,
                Path = request.PathBase.Add(request.Path),
                Query = request.QueryString.ToString(),
            }.Uri,
        };

        foreach (var header in request.Headers)
        {
            message.Headers.TryAddWithoutValidation(header.Key, header.Value.AsEnumerable());
        }

        // Le SDK lit le corps pour certaines notifications : on transmet toujours le flux.
        message.Content = new StreamContent(request.Body);

        if (!string.IsNullOrEmpty(request.ContentType))
        {
            message.Content.Headers.TryAddWithoutValidation("Content-Type", request.ContentType);
        }

        return message;
    }
}
