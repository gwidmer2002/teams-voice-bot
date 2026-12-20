using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Graph.Contracts;
using Microsoft.Graph.Models;

namespace TeamsVoiceBot.Models;

/// <summary>
/// Analyse des URL de participation Teams (adapté de l'exemple officiel EchoBot).
/// </summary>
public static class JoinInfo
{
    private static readonly Regex LongJoinUrlRegex = new(
        "https://teams\\.microsoft\\.com.*/(?<thread>[^/]+)/(?<message>[^/]+)\\?context=(?<context>{.*})",
        RegexOptions.Compiled);

    /// <summary>
    /// Analyse une URL de participation Teams (forme longue ou forme courte /meet/&lt;id&gt;).
    /// </summary>
    /// <param name="joinUrl">URL de participation copiée depuis Teams.</param>
    /// <returns>Les informations de conversation (null pour une URL courte) et de réunion.</returns>
    public static (ChatInfo? ChatInfo, MeetingInfo MeetingInfo) ParseJoinUrl(string joinUrl)
    {
        if (string.IsNullOrWhiteSpace(joinUrl))
        {
            throw new ArgumentException("L'URL de participation ne peut pas être vide.", nameof(joinUrl));
        }

        // Forme courte : https://<hôte>/meet/<joinMeetingId>?p=<code>
        // Analysée sur l'URL brute pour ne pas corrompre les "+" ou "%26" du code d'accès.
        if (TryParseShortJoinUrl(joinUrl, out var shortMeetingInfo))
        {
            return (null, shortMeetingInfo);
        }

        var decodedUrl = WebUtility.UrlDecode(joinUrl);
        var match = LongJoinUrlRegex.Match(decodedUrl);
        if (!match.Success)
        {
            throw new ArgumentException($"URL de participation impossible à analyser : {joinUrl}", nameof(joinUrl));
        }

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(match.Groups["context"].Value));
        var serializer = new DataContractJsonSerializer(typeof(Meeting));
        var context = (Meeting?)serializer.ReadObject(stream);

        if (context == null || string.IsNullOrEmpty(context.Tid))
        {
            throw new ArgumentException("URL de participation invalide : paramètre Tid manquant.", nameof(joinUrl));
        }

        var chatInfo = new ChatInfo
        {
            ThreadId = match.Groups["thread"].Value,
            MessageId = match.Groups["message"].Value,
            ReplyChainMessageId = context.MessageId,
        };

        var meetingInfo = new OrganizerMeetingInfo
        {
            Organizer = new IdentitySet
            {
                User = new Identity { Id = context.Oid },
            },
        };
        meetingInfo.Organizer.User.SetTenantId(context.Tid);

        return (chatInfo, meetingInfo);
    }

    private static bool TryParseShortJoinUrl(string joinUrl, [NotNullWhen(true)] out JoinMeetingIdMeetingInfo? meetingInfo)
    {
        meetingInfo = null;

        if (!Uri.TryCreate(joinUrl, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        const string shortJoinPathPrefix = "/meet/";
        var path = uri.AbsolutePath;
        if (!path.StartsWith(shortJoinPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var joinMeetingId = path[shortJoinPathPrefix.Length..];
        if (!IsAllDigits(joinMeetingId))
        {
            return false;
        }

        meetingInfo = new JoinMeetingIdMeetingInfo
        {
            JoinMeetingId = joinMeetingId,
            Passcode = GetQueryParameter(uri.Query, "p"),
        };

        return true;
    }

    private static bool IsAllDigits(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character < '0' || character > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static string? GetQueryParameter(string query, string name)
    {
        if (string.IsNullOrEmpty(query))
        {
            return null;
        }

        foreach (var pair in query.TrimStart('?').Split('&'))
        {
            if (pair.Length == 0)
            {
                continue;
            }

            var separatorIndex = pair.IndexOf('=');
            var key = separatorIndex < 0 ? pair : pair[..separatorIndex];

            if (!string.Equals(Uri.UnescapeDataString(key), name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (separatorIndex < 0)
            {
                return null;
            }

            var value = pair[(separatorIndex + 1)..];
            return value.Length == 0 ? null : Uri.UnescapeDataString(value);
        }

        return null;
    }
}
