using System.Security.Claims;
using Signal.Api.Models;

namespace Signal.Api.Services.Authentication;

/// <summary>
/// Resolves the data workspace for the current request. With authentication
/// enabled every user gets an isolated workspace keyed by their user id. With
/// authentication disabled the installation uses one explicit shared workspace.
/// </summary>
public static class WorkspaceContext
{
    public const string SharedWorkspaceId = "shared";
    public const string ProviderOwnerClaim = "provider_owner";

    public static string WorkspaceId(HttpContext context, bool authenticationEnabled) =>
        authenticationEnabled
            ? context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? throw new InvalidOperationException("Authenticated request has no user identifier.")
            : SharedWorkspaceId;

    /// <summary>
    /// Provider owner: the signed-in user's id, or the household owner's id
    /// when the user has joined someone else's household. Favourites and
    /// history continue to use <see cref="WorkspaceId"/> so each member keeps
    /// private state while sharing the household's providers.
    /// </summary>
    public static string? ProviderOwner(HttpContext context, bool authenticationEnabled) =>
        authenticationEnabled
            ? context.User.FindFirstValue(ProviderOwnerClaim) ?? WorkspaceId(context, authenticationEnabled)
            : null;

    public static string ProviderOwnerForUser(ApplicationUser user) =>
        string.IsNullOrWhiteSpace(user.HouseholdOwnerUserId) ? user.Id : user.HouseholdOwnerUserId;

    public static string WorkspaceForOwner(string? ownerUserId) => ownerUserId ?? SharedWorkspaceId;
}
