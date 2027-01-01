using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Stellaegis.Primitives;
using Stellaegis.Primitives.Hosting;

namespace Stellaegis.Registry.AspNetCore;

/// <summary>
/// Reads the actor of a request from the principal the host authenticated. The routes of the registry read no
/// request context, the module having no compartments: the actor of a write comes from the claims, as the
/// administration routes of Identity read it — <c>NameIdentifier</c>, <c>sub</c>, then <c>client_id</c>. A claim is
/// read with <see cref="Actor.TryParseClaim"/>: a token naming a job, <c>job:…</c>, names nobody — the registry lifts
/// its bounds for a job, which only the code writes.
/// </summary>
internal static class Callers
{
    private static readonly string[] ActorClaims = [ClaimTypes.NameIdentifier, "sub", "client_id"];

    // amr as the token names it, or as ASP.NET Core maps it when it maps inbound claims; auth_time keeps its name.
    private static readonly string[] MethodClaims = ["amr", "http://schemas.microsoft.com/claims/authnmethodsreferences"];

    // The last second a DateTimeOffset holds, 9999-12-31T23:59:59Z.
    private const long MaxSeconds = 253402300799;

    /// <summary>What the session of the principal proves: its <c>auth_time</c>, in seconds since the epoch, and whether its <c>amr</c> holds <c>mfa</c> (RFC 8176).</summary>
    public static SessionProof SessionOf(ClaimsPrincipal user)
        => new(
            long.TryParse(user.FindFirst("auth_time")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds <= MaxSeconds
                ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                : null,
            MethodClaims.SelectMany(user.FindAll).Any(claim => claim.Value == "mfa"));

    /// <summary>The actor an authenticated principal names, or <see langword="null"/> — nobody authenticated, or no claim that is an actor.</summary>
    public static Actor? ActorOf(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true)
            return null;
        foreach (var type in ActorClaims)
        {
            if (user.FindFirst(type)?.Value is { } value)
                return Actor.TryParseClaim(value, out var actor) ? actor : null;
        }
        return null;
    }

    /// <summary>The actor of the request, never <see langword="null"/>.</summary>
    /// <exception cref="InvalidOperationException">
    /// An authenticated principal carries none of the claims, a value that is not an actor, a job, or the anonymous actor
    /// of the frame: the request fails, as the request context of Primitives fails it.
    /// </exception>
    public static Actor ActorOf(HttpContext httpContext)
    {
        var user = httpContext.User;
        var anonymous = httpContext.RequestServices.GetStellaegisFrame().AnonymousActor;
        if (user.Identity?.IsAuthenticated != true)
            return anonymous;

        foreach (var type in ActorClaims)
        {
            if (user.FindFirst(type)?.Value is not { } value)
                continue;
            if (Actor.TryParseClaim(value, out var actor) && actor != anonymous)
                return actor;
            throw new InvalidOperationException(
                $"The claim {type} of the authenticated user is not an actor a token may name: '{value}'. An actor is 1 to "
                + $"{Actor.MaxLength} characters without control characters nor surrounding whitespace, never a job nor '{anonymous}'.");
        }
        throw new InvalidOperationException(
            "The authenticated user carries none of the claims an actor is read from: NameIdentifier, sub, client_id. "
            + "Recording the request as anonymous would attribute it to nobody: map the claim the token carries onto one of them.");
    }
}
