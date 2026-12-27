using System.Net.Mail;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Services.Authentication;

namespace Signal.Api.Endpoints;

public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/auth")
            .WithTags("Authentication")
            .RequireAuthorization();

        group.MapPost("/register", async (
            RegisterRequest request,
            IConfiguration configuration,
            IOptions<EmailOptions> emailOptions,
            IEmailSender emailSender,
            ILoggerFactory loggerFactory,
            SignalDbContext db,
            UserManager<ApplicationUser> users,
            CancellationToken cancellationToken) =>
        {
            if (!configuration.GetValue<bool>("Authentication:Enabled")) return Results.Conflict(new { error = "Authentication is disabled for this installation." });
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["credentials"] = ["Email and password are required."] });

            var requireVerification = configuration.GetValue<bool>("Authentication:RequireEmailVerification");
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var initialAdmin = await db.Installation
                .Where(installation => installation.Id == 1 && !installation.InitialAdminCreated)
                .ExecuteUpdateAsync(update => update.SetProperty(installation => installation.InitialAdminCreated, true), cancellationToken) == 1;
            if (!initialAdmin && !configuration.GetValue<bool>("Authentication:LocalRegistrationEnabled"))
                return Results.Conflict(new { error = "Local registration is disabled." });

            var email = request.Email.Trim();
            var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = !requireVerification };
            var created = await users.CreateAsync(user, request.Password);
            if (!created.Succeeded) return IdentityErrors(created);
            var role = initialAdmin ? "Administrator" : "User";
            var assigned = await users.AddToRoleAsync(user, role);
            if (!assigned.Succeeded) return IdentityErrors(assigned);
            await transaction.CommitAsync(cancellationToken);

            var verificationSent = false;
            if (requireVerification)
                verificationSent = await TrySendVerificationAsync(user, users, emailOptions.Value, emailSender, loggerFactory.CreateLogger("AuthEndpoints"), cancellationToken);

            return Results.Created($"/api/v1/auth/users/{user.Id}", new { user.Id, user.Email, role, initialAdmin, verificationRequired = requireVerification, verificationSent });
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapPost("/login", async (
            LoginRequest request,
            IConfiguration configuration,
            UserManager<ApplicationUser> users,
            SignInManager<ApplicationUser> signIn,
            AuthTokenService tokens) =>
        {
            if (!configuration.GetValue<bool>("Authentication:Enabled")) return Results.Conflict(new { error = "Authentication is disabled for this installation." });
            var user = await users.FindByEmailAsync(request.Email?.Trim() ?? "");
            if (user is null) return Results.Unauthorized();
            var result = await signIn.CheckPasswordSignInAsync(user, request.Password ?? "", lockoutOnFailure: true);
            if (result.Succeeded) return Results.Ok(await tokens.CreateSessionAsync(user));
            if (result.IsNotAllowed && !user.EmailConfirmed)
                return Results.Json(new { error = "Verify your email address before signing in.", code = "email_not_verified" }, statusCode: StatusCodes.Status403Forbidden);
            return Results.Unauthorized();
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapPost("/verify-email", async (
            VerifyEmailRequest request,
            UserManager<ApplicationUser> users,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Token))
                return Results.Problem("The verification link is incomplete.", statusCode: StatusCodes.Status400BadRequest);
            var user = await users.FindByEmailAsync(request.Email.Trim());
            if (user is null)
                return Results.Problem("This verification link is invalid or has expired.", statusCode: StatusCodes.Status400BadRequest);
            var confirmed = await users.ConfirmEmailAsync(user, request.Token);
            return confirmed.Succeeded
                ? Results.NoContent()
                : Results.Problem("This verification link is invalid or has expired.", statusCode: StatusCodes.Status400BadRequest);
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapPost("/resend-verification", async (
            ResendVerificationRequest request,
            IConfiguration configuration,
            IOptions<EmailOptions> emailOptions,
            IEmailSender emailSender,
            ILoggerFactory loggerFactory,
            UserManager<ApplicationUser> users,
            CancellationToken cancellationToken) =>
        {
            if (!configuration.GetValue<bool>("Authentication:Enabled")) return Results.Conflict(new { error = "Authentication is disabled for this installation." });
            if (!configuration.GetValue<bool>("Authentication:RequireEmailVerification")) return Results.NoContent();
            if (!emailOptions.Value.Enabled) return Results.Problem("Email delivery is not configured for this installation.", statusCode: StatusCodes.Status503ServiceUnavailable);
            if (string.IsNullOrWhiteSpace(request.Email)) return Results.Accepted();
            var user = await users.FindByEmailAsync(request.Email.Trim());
            if (user is not null && !user.EmailConfirmed)
                await TrySendVerificationAsync(user, users, emailOptions.Value, emailSender, loggerFactory.CreateLogger("AuthEndpoints"), cancellationToken);
            return Results.Accepted();
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapPost("/forgot-password", async (
            ForgotPasswordRequest request,
            IConfiguration configuration,
            IOptions<EmailOptions> emailOptions,
            IEmailSender emailSender,
            ILoggerFactory loggerFactory,
            UserManager<ApplicationUser> users,
            CancellationToken cancellationToken) =>
        {
            if (!configuration.GetValue<bool>("Authentication:Enabled")) return Results.Conflict(new { error = "Authentication is disabled for this installation." });
            if (!emailOptions.Value.Enabled) return Results.Problem("Email delivery is not configured for this installation.", statusCode: StatusCodes.Status503ServiceUnavailable);
            if (string.IsNullOrWhiteSpace(request.Email)) return Results.Accepted();
            var user = await users.FindByEmailAsync(request.Email.Trim());
            if (user is not null && (!configuration.GetValue<bool>("Authentication:RequireEmailVerification") || user.EmailConfirmed))
            {
                try
                {
                    var token = await users.GeneratePasswordResetTokenAsync(user);
                    var link = BuildLink(emailOptions.Value, $"resetEmail={Uri.EscapeDataString(user.Email ?? request.Email.Trim())}&resetToken={Uri.EscapeDataString(token)}");
                    await emailSender.SendAsync(
                        user.Email!,
                        "Reset your Signal password",
                        $"Use this link to reset your Signal password:\n\n{link}\n\nIf you did not request a password reset, you can ignore this email.",
                        cancellationToken);
                }
                catch (Exception exception)
                {
                    loggerFactory.CreateLogger("AuthEndpoints").LogError(exception, "Could not send a password reset email.");
                }
            }
            return Results.Accepted();
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapPost("/reset-password", async (
            ResetPasswordRequest request,
            IConfiguration configuration,
            UserManager<ApplicationUser> users,
            AuthTokenService tokens,
            CancellationToken cancellationToken) =>
        {
            if (!configuration.GetValue<bool>("Authentication:Enabled")) return Results.Conflict(new { error = "Authentication is disabled for this installation." });
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrWhiteSpace(request.NewPassword))
                return Results.Problem("The password reset request is incomplete.", statusCode: StatusCodes.Status400BadRequest);
            var user = await users.FindByEmailAsync(request.Email.Trim());
            if (user is null)
                return Results.Problem("This password reset link is invalid or has expired.", statusCode: StatusCodes.Status400BadRequest);
            var reset = await users.ResetPasswordAsync(user, request.Token, request.NewPassword);
            if (!reset.Succeeded) return IdentityErrors(reset);
            await tokens.RevokeUserSessionsAsync(user.Id, cancellationToken);
            return Results.NoContent();
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapPost("/refresh", async (
            RefreshRequest request,
            IConfiguration configuration,
            UserManager<ApplicationUser> users,
            AuthTokenService tokens) =>
        {
            if (!configuration.GetValue<bool>("Authentication:Enabled")) return Results.Conflict(new { error = "Authentication is disabled for this installation." });
            if (string.IsNullOrWhiteSpace(request.RefreshToken)) return Results.Unauthorized();
            var response = await tokens.RotateRefreshTokenAsync(request.RefreshToken, users);
            return response is null ? Results.Unauthorized() : Results.Ok(response);
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapGet("/me", async (ClaimsPrincipal principal, UserManager<ApplicationUser> users) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();
            var ownerId = WorkspaceContext.ProviderOwnerForUser(user);
            return Results.Ok(new
            {
                user.Id,
                user.Email,
                Roles = await users.GetRolesAsync(user),
                HouseholdOwnerUserId = ownerId,
                IsHouseholdOwner = ownerId == user.Id
            });
        });

        group.MapGet("/household", async (
            ClaimsPrincipal principal,
            UserManager<ApplicationUser> users,
            SignalDbContext db,
            CancellationToken cancellationToken) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();
            var ownerId = WorkspaceContext.ProviderOwnerForUser(user);
            var owner = await users.FindByIdAsync(ownerId);
            var members = await db.Users.AsNoTracking()
                .Where(item => item.Id == ownerId || item.HouseholdOwnerUserId == ownerId)
                .OrderBy(item => item.Email)
                .Select(item => new HouseholdMember(item.Id, item.Email, item.Id == ownerId))
                .ToListAsync(cancellationToken);
            var isOwner = ownerId == user.Id;
            var invites = isOwner
                ? await db.HouseholdInvites.AsNoTracking()
                    .Where(item => item.HouseholdOwnerUserId == ownerId
                        && item.AcceptedAtUtc == null
                        && item.RevokedAtUtc == null
                        && item.ExpiresAtUtc > DateTime.UtcNow)
                    .OrderByDescending(item => item.CreatedAtUtc)
                    .Select(item => new HouseholdInviteSummary(item.Id, item.Email, item.CreatedAtUtc, item.ExpiresAtUtc))
                    .ToListAsync(cancellationToken)
                : [];
            return Results.Ok(new HouseholdSummary(ownerId, owner?.Email ?? user.Email ?? "", isOwner, members, invites));
        });

        group.MapPost("/invites", async (
            InviteMemberRequest request,
            ClaimsPrincipal principal,
            IConfiguration configuration,
            IOptions<EmailOptions> emailOptions,
            IEmailSender emailSender,
            ILoggerFactory loggerFactory,
            UserManager<ApplicationUser> users,
            SignalDbContext db,
            CancellationToken cancellationToken) =>
        {
            if (!configuration.GetValue<bool>("Authentication:Enabled"))
                return Results.Conflict(new { error = "Authentication is disabled for this installation." });
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();
            if (!string.IsNullOrWhiteSpace(user.HouseholdOwnerUserId))
                return Results.Problem("Only the household owner can invite members.", statusCode: StatusCodes.Status403Forbidden);

            var email = request.Email?.Trim();
            if (string.IsNullOrWhiteSpace(email) || !MailAddress.TryCreate(email, out _))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["Enter a valid email address."] });
            if (!EmailConfiguration.IsConfigured(emailOptions.Value))
                return Results.Problem("Email delivery is not configured for this installation.", statusCode: StatusCodes.Status503ServiceUnavailable);
            if (await users.FindByEmailAsync(email) is not null)
                return Results.Conflict(new { error = "An account with this email already exists." });

            var normalizedEmail = email.ToLowerInvariant();
            var now = DateTime.UtcNow;
            var pending = await db.HouseholdInvites
                .Where(item => item.HouseholdOwnerUserId == user.Id
                    && item.Email == normalizedEmail
                    && item.AcceptedAtUtc == null
                    && item.RevokedAtUtc == null)
                .ToListAsync(cancellationToken);
            foreach (var item in pending) item.RevokedAtUtc = now;

            var token = AuthTokenService.CreateOpaqueToken();
            var invite = new HouseholdInvite
            {
                Id = Guid.NewGuid(),
                Email = normalizedEmail,
                InviterUserId = user.Id,
                HouseholdOwnerUserId = user.Id,
                TokenHash = AuthTokenService.Hash(token),
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddDays(7)
            };
            db.HouseholdInvites.Add(invite);
            await db.SaveChangesAsync(cancellationToken);

            try
            {
                var link = BuildLink(emailOptions.Value, $"inviteEmail={Uri.EscapeDataString(normalizedEmail)}&inviteToken={Uri.EscapeDataString(token)}");
                await emailSender.SendAsync(
                    normalizedEmail,
                    "Join Signal",
                    $"You have been invited to join Signal and share the household's TV providers.\n\nUse this link to set your password and verify your email address:\n\n{link}\n\nIf you were not expecting this invitation, you can ignore this email.",
                    cancellationToken);
            }
            catch (Exception exception)
            {
                loggerFactory.CreateLogger("AuthEndpoints").LogError(exception, "Could not send a household invitation email.");
                invite.RevokedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                return Results.Problem("The invitation email could not be sent.", statusCode: StatusCodes.Status502BadGateway);
            }

            return Results.Created($"/api/v1/auth/invites/{invite.Id}", new HouseholdInviteSummary(invite.Id, invite.Email, invite.CreatedAtUtc, invite.ExpiresAtUtc));
        }).RequireRateLimiting("auth");

        group.MapDelete("/invites/{id:guid}", async (
            Guid id,
            ClaimsPrincipal principal,
            UserManager<ApplicationUser> users,
            SignalDbContext db,
            CancellationToken cancellationToken) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();
            if (!string.IsNullOrWhiteSpace(user.HouseholdOwnerUserId))
                return Results.Problem("Only the household owner can manage invitations.", statusCode: StatusCodes.Status403Forbidden);
            var invite = await db.HouseholdInvites.SingleOrDefaultAsync(
                item => item.Id == id && item.HouseholdOwnerUserId == user.Id, cancellationToken);
            if (invite is null) return Results.NotFound();
            if (invite.AcceptedAtUtc is null && invite.RevokedAtUtc is null)
            {
                invite.RevokedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
            }
            return Results.NoContent();
        });

        group.MapDelete("/household/members/{id}", async (
            string id,
            ClaimsPrincipal principal,
            UserManager<ApplicationUser> users,
            SignalDbContext db,
            AuthTokenService tokens,
            CancellationToken cancellationToken) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();
            if (!string.IsNullOrWhiteSpace(user.HouseholdOwnerUserId))
                return Results.Problem("Only the household owner can remove members.", statusCode: StatusCodes.Status403Forbidden);
            if (id == user.Id)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["member"] = ["The household owner cannot remove themselves here."] });
            var updated = await db.Users
                .Where(item => item.Id == id && item.HouseholdOwnerUserId == user.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.HouseholdOwnerUserId, (string?)null), cancellationToken);
            if (updated == 0) return Results.NotFound();
            await tokens.RevokeUserSessionsAsync(id, cancellationToken);
            return Results.NoContent();
        });

        group.MapPost("/accept-invite", async (
            AcceptInviteRequest request,
            IConfiguration configuration,
            UserManager<ApplicationUser> users,
            SignalDbContext db,
            CancellationToken cancellationToken) =>
        {
            if (!configuration.GetValue<bool>("Authentication:Enabled"))
                return Results.Conflict(new { error = "Authentication is disabled for this installation." });
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrWhiteSpace(request.Password))
                return Results.Problem("The invitation request is incomplete.", statusCode: StatusCodes.Status400BadRequest);

            var normalizedEmail = request.Email.Trim().ToLowerInvariant();
            var tokenHash = AuthTokenService.Hash(request.Token.Trim());
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var invite = await db.HouseholdInvites.SingleOrDefaultAsync(
                item => item.TokenHash == tokenHash
                    && item.Email == normalizedEmail
                    && item.AcceptedAtUtc == null
                    && item.RevokedAtUtc == null,
                cancellationToken);
            if (invite is null || invite.ExpiresAtUtc <= DateTime.UtcNow)
                return Results.Problem("This invitation link is invalid or has expired.", statusCode: StatusCodes.Status400BadRequest);
            var owner = await users.FindByIdAsync(invite.HouseholdOwnerUserId);
            if (owner is null || !string.IsNullOrWhiteSpace(owner.HouseholdOwnerUserId))
                return Results.Problem("This invitation link is invalid or has expired.", statusCode: StatusCodes.Status400BadRequest);
            if (await users.FindByEmailAsync(normalizedEmail) is not null)
                return Results.Conflict(new { error = "An account with this email already exists." });

            var user = new ApplicationUser
            {
                UserName = normalizedEmail,
                Email = normalizedEmail,
                EmailConfirmed = true,
                HouseholdOwnerUserId = invite.HouseholdOwnerUserId
            };
            var created = await users.CreateAsync(user, request.Password);
            if (!created.Succeeded) return IdentityErrors(created);
            var assigned = await users.AddToRoleAsync(user, "User");
            if (!assigned.Succeeded) return IdentityErrors(assigned);
            invite.AcceptedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapPost("/delete-account", async (
            DeleteAccountRequest request,
            ClaimsPrincipal principal,
            UserManager<ApplicationUser> users,
            SignalDbContext db,
            AuthTokenService tokens,
            CancellationToken cancellationToken) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.Password) || !await users.CheckPasswordAsync(user, request.Password))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = ["Password is incorrect."] });
            var roles = await users.GetRolesAsync(user);
            if (roles.Contains("Administrator"))
            {
                var administrators = await users.GetUsersInRoleAsync("Administrator");
                if (administrators.Count <= 1)
                    return Results.Conflict(new { error = "The last administrator account cannot be deleted." });
            }

            var userId = user.Id;
            var memberIds = await db.Users.AsNoTracking()
                .Where(item => item.HouseholdOwnerUserId == userId)
                .Select(item => item.Id)
                .ToListAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = DateTime.UtcNow;
            if (memberIds.Count > 0)
            {
                await db.Users
                    .Where(item => item.HouseholdOwnerUserId == userId)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.HouseholdOwnerUserId, (string?)null), cancellationToken);
                await db.AuthSessions
                    .Where(item => memberIds.Contains(item.UserId) && item.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.RevokedAtUtc, now), cancellationToken);
            }
            await db.HouseholdInvites
                .Where(item => item.InviterUserId == userId || item.HouseholdOwnerUserId == userId)
                .ExecuteDeleteAsync(cancellationToken);
            await db.UserChannelStates.Where(item => item.WorkspaceId == userId).ExecuteDeleteAsync(cancellationToken);
            await db.AuthSessions.Where(item => item.UserId == userId).ExecuteDeleteAsync(cancellationToken);
            await db.Providers.Where(item => item.OwnerUserId == userId).ExecuteDeleteAsync(cancellationToken);
            var deleted = await users.DeleteAsync(user);
            if (!deleted.Succeeded)
            {
                await transaction.RollbackAsync(cancellationToken);
                return IdentityErrors(deleted);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        group.MapPost("/logout", async (ClaimsPrincipal principal, AuthTokenService tokens) =>
        {
            var session = principal.FindFirstValue("session_id");
            return Guid.TryParse(session, out var sessionId) && await tokens.RevokeSessionAsync(sessionId)
                ? Results.NoContent()
                : Results.Unauthorized();
        });

        group.MapPost("/change-password", async (
            ChangePasswordRequest request,
            ClaimsPrincipal principal,
            UserManager<ApplicationUser> users,
            AuthTokenService tokens) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();
            var changed = await users.ChangePasswordAsync(user, request.CurrentPassword ?? "", request.NewPassword ?? "");
            if (!changed.Succeeded) return IdentityErrors(changed);
            await tokens.RevokeUserSessionsAsync(user.Id);
            return Results.NoContent();
        });

        group.MapGet("/users", async (UserManager<ApplicationUser> users) =>
            Results.Ok(await users.Users.AsNoTracking().OrderBy(user => user.Email)
                .Select(user => new { user.Id, user.Email, user.UserName }).ToListAsync()))
            .RequireAuthorization(policy => policy.RequireRole("Administrator"));

        return group;
    }

    private static async Task<bool> TrySendVerificationAsync(
        ApplicationUser user,
        UserManager<ApplicationUser> users,
        EmailOptions emailOptions,
        IEmailSender emailSender,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            var token = await users.GenerateEmailConfirmationTokenAsync(user);
            var link = BuildLink(emailOptions, $"verifyEmail={Uri.EscapeDataString(user.Email ?? "")}&verifyToken={Uri.EscapeDataString(token)}");
            await emailSender.SendAsync(
                user.Email!,
                "Verify your Signal account",
                $"Confirm your email address to finish setting up your Signal account:\n\n{link}\n\nIf you did not create this account, you can ignore this email.",
                cancellationToken);
            return true;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not send a verification email.");
            return false;
        }
    }

    private static string BuildLink(EmailOptions options, string query) =>
        $"{options.PublicBaseUrl.TrimEnd('/')}/?{query}";

    private static IResult IdentityErrors(IdentityResult result) =>
        Results.ValidationProblem(result.Errors.GroupBy(error => error.Code)
            .ToDictionary(group => group.Key, group => group.Select(error => error.Description).ToArray()));
}

public sealed record RegisterRequest(string? Email, string? Password);
public sealed record LoginRequest(string? Email, string? Password);
public sealed record RefreshRequest(string? RefreshToken);
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
public sealed record VerifyEmailRequest(string? Email, string? Token);
public sealed record ResendVerificationRequest(string? Email);
public sealed record ForgotPasswordRequest(string? Email);
public sealed record ResetPasswordRequest(string? Email, string? Token, string? NewPassword);
public sealed record InviteMemberRequest(string? Email);
public sealed record AcceptInviteRequest(string? Email, string? Token, string? Password);
public sealed record DeleteAccountRequest(string? Password);
public sealed record HouseholdMember(string Id, string? Email, bool IsOwner);
public sealed record HouseholdInviteSummary(Guid Id, string Email, DateTime CreatedAtUtc, DateTime ExpiresAtUtc);
public sealed record HouseholdSummary(string OwnerUserId, string OwnerEmail, bool IsOwner, IReadOnlyList<HouseholdMember> Members, IReadOnlyList<HouseholdInviteSummary> Invites);
