using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Signal.Api.Data;
using Signal.Api.Models;

namespace Signal.Api.Services.Authentication;

public sealed class AccessTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    SignalDbContext db,
    UserManager<ApplicationUser> userManager)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        var token = header[7..].Trim();
        if (token.Length == 0) return AuthenticateResult.Fail("Invalid bearer token.");

        var hash = AuthTokenService.Hash(token);
        var now = DateTimeOffset.UtcNow;
        var session = await db.AuthSessions.AsNoTracking().SingleOrDefaultAsync(item =>
            item.AccessTokenHash == hash && item.RevokedAtUtc == null);
        if (session is null || session.AccessExpiresAtUtc <= now) return AuthenticateResult.Fail("Invalid or expired bearer token.");
        var user = await userManager.FindByIdAsync(session.UserId);
        if (user is null || user.LockoutEnd > now) return AuthenticateResult.Fail("Invalid bearer token.");

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.UserName ?? user.Email ?? user.Id),
            new(ClaimTypes.Email, user.Email ?? ""),
            new(WorkspaceContext.ProviderOwnerClaim, WorkspaceContext.ProviderOwnerForUser(user)),
            new("session_id", session.Id.ToString("D"))
        };
        foreach (var role in await userManager.GetRolesAsync(user)) claims.Add(new Claim(ClaimTypes.Role, role));
        var identity = new ClaimsIdentity(claims, Scheme.Name, ClaimTypes.Name, ClaimTypes.Role);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}
