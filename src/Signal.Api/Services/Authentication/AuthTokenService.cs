using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Signal.Api.Data;
using Signal.Api.Models;

namespace Signal.Api.Services.Authentication;

public sealed class AuthTokenService(SignalDbContext db)
{
    private static readonly TimeSpan AccessLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(30);

    public async Task<TokenResponse> CreateSessionAsync(ApplicationUser user, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var accessToken = NewToken();
        var refreshToken = NewToken();
        var session = new AuthSession
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            AccessTokenHash = Hash(accessToken),
            RefreshTokenHash = Hash(refreshToken),
            AccessExpiresAtUtc = now.Add(AccessLifetime),
            RefreshExpiresAtUtc = now.Add(RefreshLifetime)
        };
        db.AuthSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        return new TokenResponse(accessToken, refreshToken, (int)AccessLifetime.TotalSeconds, user.Id, user.Email ?? "");
    }

    public async Task<TokenResponse?> RotateRefreshTokenAsync(string refreshToken, UserManager<ApplicationUser> userManager, CancellationToken cancellationToken = default)
    {
        var oldHash = Hash(refreshToken);
        var session = await db.AuthSessions.SingleOrDefaultAsync(
            item => item.RefreshTokenHash == oldHash && item.RevokedAtUtc == null,
            cancellationToken);
        if (session is null || session.RefreshExpiresAtUtc <= DateTimeOffset.UtcNow) return null;
        var user = await userManager.FindByIdAsync(session.UserId);
        if (user is null || user.LockoutEnd > DateTimeOffset.UtcNow) return null;

        var now = DateTimeOffset.UtcNow;
        var accessToken = NewToken();
        var nextRefreshToken = NewToken();
        session.AccessTokenHash = Hash(accessToken);
        session.RefreshTokenHash = Hash(nextRefreshToken);
        session.AccessExpiresAtUtc = now.Add(AccessLifetime);
        session.RefreshExpiresAtUtc = now.Add(RefreshLifetime);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;
        }
        return new TokenResponse(accessToken, nextRefreshToken, (int)AccessLifetime.TotalSeconds, user.Id, user.Email ?? "");
    }

    public async Task<bool> RevokeSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        return await db.AuthSessions.Where(item => item.Id == sessionId && item.RevokedAtUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.RevokedAtUtc, now), cancellationToken) == 1;
    }

    public Task RevokeUserSessionsAsync(string userId, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        return db.AuthSessions.Where(item => item.UserId == userId && item.RevokedAtUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.RevokedAtUtc, now), cancellationToken);
    }

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    public static string CreateOpaqueToken() => NewToken();
    private static string NewToken() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
}

public sealed record TokenResponse(string AccessToken, string RefreshToken, int ExpiresIn, string UserId, string Email, string TokenType = "Bearer");
