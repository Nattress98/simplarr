using Microsoft.AspNetCore.Identity;

namespace Signal.Api.Models;

public sealed class ApplicationUser : IdentityUser
{
    /// <summary>
    /// When set, this user shares the providers owned by the referenced
    /// household owner. Favourites and watch history stay keyed by this user's
    /// own id, so every member keeps a private workspace.
    /// </summary>
    public string? HouseholdOwnerUserId { get; set; }
}
