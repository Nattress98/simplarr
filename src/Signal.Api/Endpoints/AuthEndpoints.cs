using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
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
            SignalDbContext db,
            UserManager<ApplicationUser> users,
            CancellationToken cancellationToken) =>
        {
            if (!configuration.GetValue<bool>("Authentication:Enabled")) return Results.Conflict(new { error = "Authentication is disabled for this installation." });
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["credentials"] = ["Email and password are required."] });

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var initialAdmin = await db.Installation
                .Where(installation => installation.Id == 1 && !installation.InitialAdminCreated)
                .ExecuteUpdateAsync(update => update.SetProperty(installation => installation.InitialAdminCreated, true), cancellationToken) == 1;
            if (!initialAdmin && !configuration.GetValue<bool>("Authentication:LocalRegistrationEnabled"))
                return Results.Conflict(new { error = "Local registration is disabled." });

            var email = request.Email.Trim();
            var user = new ApplicationUser { UserName = email, Email = email };
            var created = await users.CreateAsync(user, request.Password);
            if (!created.Succeeded) return IdentityErrors(created);
            var role = initialAdmin ? "Administrator" : "User";
            var assigned = await users.AddToRoleAsync(user, role);
            if (!assigned.Succeeded) return IdentityErrors(assigned);
            await transaction.CommitAsync(cancellationToken);
            return Results.Created($"/api/v1/auth/users/{user.Id}", new { user.Id, user.Email, role, initialAdmin });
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
            return result.Succeeded ? Results.Ok(await tokens.CreateSessionAsync(user)) : Results.Unauthorized();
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
            return user is null ? Results.Unauthorized() : Results.Ok(new { user.Id, user.Email, Roles = await users.GetRolesAsync(user) });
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

    private static IResult IdentityErrors(IdentityResult result) =>
        Results.ValidationProblem(result.Errors.GroupBy(error => error.Code)
            .ToDictionary(group => group.Key, group => group.Select(error => error.Description).ToArray()));
}

public sealed record RegisterRequest(string? Email, string? Password);
public sealed record LoginRequest(string? Email, string? Password);
public sealed record RefreshRequest(string? RefreshToken);
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
