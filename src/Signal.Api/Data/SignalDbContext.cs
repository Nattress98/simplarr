using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Signal.Api.Models;
using Signal.Api.Models.Notifications;
using Signal.Api.Models.Sports;

namespace Signal.Api.Data;

public sealed class SignalDbContext(DbContextOptions<SignalDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<InstallationSettings> Installation => Set<InstallationSettings>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    public DbSet<HouseholdInvite> HouseholdInvites => Set<HouseholdInvite>();
    public DbSet<IptvProvider> Providers => Set<IptvProvider>();
    public DbSet<LiveChannel> Channels => Set<LiveChannel>();
    public DbSet<UserChannelState> UserChannelStates => Set<UserChannelState>();
    public DbSet<Competition> Competitions => Set<Competition>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Fixture> Fixtures => Set<Fixture>();
    public DbSet<Broadcast> Broadcasts => Set<Broadcast>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<NotificationSubscription> NotificationSubscriptions => Set<NotificationSubscription>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<InstallationSettings>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(100).IsRequired();
            entity.Property(x => x.AuthenticationEnabled).IsRequired();
            entity.Property(x => x.LocalRegistrationEnabled).IsRequired();
            entity.Property(x => x.InitialAdminCreated).IsRequired();
            entity.Property(x => x.CreatedAtUtc).IsRequired();
        });
        modelBuilder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(x => x.HouseholdOwnerUserId).HasMaxLength(450);
            entity.HasIndex(x => x.HouseholdOwnerUserId);
        });
        modelBuilder.Entity<HouseholdInvite>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Email).HasMaxLength(256).IsRequired();
            entity.Property(x => x.InviterUserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.HouseholdOwnerUserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => new { x.HouseholdOwnerUserId, x.Email });
            entity.HasIndex(x => new { x.HouseholdOwnerUserId, x.AcceptedAtUtc, x.RevokedAtUtc });
        });
        modelBuilder.Entity<AuthSession>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.AccessTokenHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.RefreshTokenHash).HasMaxLength(64).IsConcurrencyToken().IsRequired();
            entity.HasIndex(x => x.AccessTokenHash).IsUnique();
            entity.HasIndex(x => x.RefreshTokenHash).IsUnique();
            entity.HasIndex(x => new { x.UserId, x.RevokedAtUtc });
        });
        modelBuilder.Entity<IptvProvider>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Type).HasMaxLength(20).IsRequired();
            entity.Property(x => x.OwnerUserId).HasMaxLength(450);
            entity.Property(x => x.ProtectedCredentials).IsRequired();
            entity.HasIndex(x => x.Name);
            entity.HasIndex(x => x.OwnerUserId);
        });
        modelBuilder.Entity<LiveChannel>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SyncKey).HasMaxLength(64).IsRequired();
            entity.Property(x => x.OriginalName).HasMaxLength(500).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(500).IsRequired();
            entity.Property(x => x.ProtectedStreamUrl).IsRequired();
            entity.Property(x => x.SearchText).HasMaxLength(1800).IsRequired();
            entity.HasOne(x => x.Provider).WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.ProviderId, x.SyncKey }).IsUnique();
            entity.HasIndex(x => new { x.IsAvailable, x.Category, x.Name });
            entity.HasIndex(x => new { x.IsAvailable, x.Language });
            entity.HasIndex(x => new { x.IsAvailable, x.Quality });
            entity.HasIndex(x => x.EpgChannelId);
        });
        modelBuilder.Entity<UserChannelState>(entity =>
        {
            entity.HasKey(x => new { x.WorkspaceId, x.ChannelId });
            entity.Property(x => x.WorkspaceId).HasMaxLength(450).IsRequired();
            entity.HasOne(x => x.Channel).WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.WorkspaceId, x.IsFavorite });
            entity.HasIndex(x => new { x.ChannelId, x.WorkspaceId });
        });

        // Sports entities configuration
        modelBuilder.Entity<Competition>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ExternalId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Code).HasMaxLength(20);
            entity.Property(x => x.LogoUrl).HasMaxLength(500);
            entity.Property(x => x.Region).HasMaxLength(100);
            entity.Property(x => x.Country).HasMaxLength(100);
            entity.Property(x => x.Sport).HasMaxLength(50).IsRequired().HasDefaultValue("Soccer");
            entity.HasIndex(x => x.ExternalId).IsUnique();
            entity.HasIndex(x => x.Name);
        });

        modelBuilder.Entity<Team>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ExternalId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
            entity.Property(x => x.LogoUrl).HasMaxLength(500);
            entity.Property(x => x.ShortName).HasMaxLength(50);
            entity.Property(x => x.Country).HasMaxLength(100);
            entity.HasIndex(x => x.ExternalId).IsUnique();
            entity.HasIndex(x => x.Name);
        });

        modelBuilder.Entity<Fixture>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ExternalId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(40).IsRequired();
            entity.Property(x => x.HasExactStartTime).IsRequired().HasDefaultValue(true);
            entity.Property(x => x.SessionsJson);
            entity.Property(x => x.Name).HasMaxLength(300);
            entity.Property(x => x.Venue).HasMaxLength(200);
            entity.HasOne(x => x.Competition).WithMany().HasForeignKey(x => x.CompetitionId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.HomeTeam).WithMany().HasForeignKey(x => x.HomeTeamId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.AwayTeam).WithMany().HasForeignKey(x => x.AwayTeamId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => x.ExternalId).IsUnique();
            entity.HasIndex(x => x.CompetitionId);
            entity.HasIndex(x => x.HomeTeamId);
            entity.HasIndex(x => x.AwayTeamId);
            entity.HasIndex(x => x.ScheduledAtUtc);
            entity.HasIndex(x => x.Status);
        });

        modelBuilder.Entity<Broadcast>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ProgrammeTitle).HasMaxLength(500);
            entity.HasOne(x => x.Fixture).WithMany(x => x.Broadcasts).HasForeignKey(x => x.FixtureId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.Channel).WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.FixtureId, x.ChannelId }).IsUnique();
            entity.HasIndex(x => x.StartUtc);
        });

        // Notification entities configuration
        modelBuilder.Entity<Notification>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Type).HasMaxLength(40).IsRequired();
            entity.Property(x => x.Title).HasMaxLength(500).IsRequired();
            entity.Property(x => x.Message).HasMaxLength(1000);
            entity.Property(x => x.RelatedEntityType).HasMaxLength(40);
            entity.Property(x => x.ActionUrl).HasMaxLength(500);
            entity.HasIndex(x => new { x.UserId, x.DeletedAtUtc, x.CreatedAtUtc });
            entity.HasIndex(x => new { x.UserId, x.ReadAtUtc });
        });

        modelBuilder.Entity<PushSubscription>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Endpoint).HasMaxLength(2000).IsRequired();
            entity.Property(x => x.P256dh).HasMaxLength(500).IsRequired();
            entity.Property(x => x.Auth).HasMaxLength(500).IsRequired();
            entity.HasIndex(x => new { x.UserId, x.Endpoint }).IsUnique();
        });

        modelBuilder.Entity<NotificationSubscription>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Type).HasMaxLength(40).IsRequired();
            entity.HasIndex(x => new { x.UserId, x.Type, x.EntityId }).IsUnique();
        });
    }
}

public sealed class InstallationSettings
{
    public int Id { get; set; }
    public string Name { get; set; } = "Signal";
    public bool AuthenticationEnabled { get; set; }
    public bool LocalRegistrationEnabled { get; set; }
    public bool InitialAdminCreated { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
