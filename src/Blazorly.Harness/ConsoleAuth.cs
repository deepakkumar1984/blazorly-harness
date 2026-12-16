using System.Net;
using System.Security.Cryptography;
using System.Text;
using Blazorly.Harness.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace Blazorly.Harness.Web;

/// <summary>
/// Token gate for the console: genuine direct loopback requests bypass the gate so a
/// default localhost bind stays frictionless; anything arriving over the network OR
/// through a reverse proxy / domain tunnel (<c>cloudflared</c>, Caddy, Nginx, Tailscale)
/// must authenticate via the persistent host token, a paired device token (<c>blz_dev_…</c>),
/// or an explicit <c>--token</c> override.
/// </summary>
public sealed class UiAccessGate
{
    public const string QueryParameter = "token";
    public const string CookieName = "blazorly_auth";
    public const string HeaderScheme = "Bearer";

    private static readonly string[] ProxyHeaderNames =
    [
        "X-Forwarded-For",
        "X-Forwarded-Host",
        "X-Forwarded-Proto",
        "Forwarded",
        "CF-Connecting-IP",
        "Cf-Ray",
        "X-Real-IP",
    ];

    private RemoteAccessStore? _store;

    public string Token { get; }

    /// <summary>True when the token was pinned via --token rather than minted/persisted automatically.</summary>
    public bool Pinned { get; }

    public UiAccessGate(string? pinned, RemoteAccessStore? store = null)
    {
        _store = store;
        if (!string.IsNullOrWhiteSpace(pinned))
        {
            Token = pinned.Trim();
            Pinned = true;
        }
        else if (store is not null)
        {
            Token = store.HostToken;
            Pinned = false;
        }
        else
        {
            Token = Generate();
            Pinned = false;
        }
    }

    public void AttachStore(RemoteAccessStore store) => _store = store;

    public static string Generate()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return WebEncoders.Base64UrlEncode(bytes);
    }

    public bool IsAuthorized(HttpContext context) => TryMatchPresentedToken(context, out _);

    public bool TryMatchPresentedToken(HttpContext context, out string? matchedToken)
    {
        matchedToken = null;
        if (IsDirectLoopbackRequest(context))
            return true;

        if (context.Request.Query.TryGetValue(QueryParameter, out var query) && Matches(query.ToString()))
        {
            matchedToken = query.ToString().Trim();
            return true;
        }
        if (context.Request.Cookies.TryGetValue(CookieName, out var cookie) && Matches(cookie))
        {
            matchedToken = cookie.Trim();
            return true;
        }
        var authorization = context.Request.Headers.Authorization.ToString();
        if (authorization.StartsWith(HeaderScheme + " ", StringComparison.OrdinalIgnoreCase))
        {
            var bearer = authorization[(HeaderScheme.Length + 1)..].Trim();
            if (Matches(bearer))
            {
                matchedToken = bearer;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// True only when the TCP peer is loopback AND the request did not arrive via a reverse
    /// proxy or tunnel (e.g. cloudflared, Caddy, Nginx, Tailscale Serve/Funnel, or custom Host).
    /// </summary>
    public static bool IsDirectLoopbackRequest(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote))
            return false;

        foreach (var header in ProxyHeaderNames)
        {
            if (context.Request.Headers.ContainsKey(header))
                return false;
        }

        if (context.Request.Host.HasValue)
        {
            var host = context.Request.Host.Host;
            if (!string.IsNullOrEmpty(host)
                && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                && !host.Equals("127.0.0.1", StringComparison.Ordinal)
                && !host.Equals("::1", StringComparison.Ordinal)
                && !host.Equals("[::1]", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Session cookie so refreshes and in-app navigation survive without the query.</summary>
    public void IssueCookie(HttpContext context, string? explicitToken = null)
    {
        var isHttps = context.Request.IsHttps
            || string.Equals(context.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase);

        context.Response.Cookies.Append(CookieName, string.IsNullOrWhiteSpace(explicitToken) ? Token : explicitToken.Trim(), new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            Secure = isHttps,
            Path = "/",
            MaxAge = TimeSpan.FromDays(90),
        });
    }

    public static string LockedPage { get; } =
        """
        <!doctype html><html><body style="font-family:sans-serif;max-width:42em;margin:4em auto;padding:0 1em">
        <h1>Blazorly console locked</h1>
        <p>Open the URL printed when the server started &mdash; it carries <code>?token=&hellip;</code>,
        or run <code>blazorly pair</code> on the host to pair a device.</p>
        </body></html>
        """;

    public bool MatchesToken(string? candidate) => Matches(candidate);

    private bool Matches(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate)) return false;
        var trimmed = candidate.Trim();
        var presented = Encoding.UTF8.GetBytes(trimmed);
        var expected = Encoding.UTF8.GetBytes(Token);
        if (presented.Length == expected.Length && CryptographicOperations.FixedTimeEquals(presented, expected))
            return true;

        return _store is not null && _store.ValidateToken(trimmed);
    }
}
