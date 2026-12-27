using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Signal.Api.Models;
using Signal.Api.Models.Sports;

namespace Signal.Api.Data;

public sealed class SignalDbContext(DbContextOptions<SignalDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<InstallationSettings> Installation => Set<InstallationSettings>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    public DbSet<IptvProvider> Providers => Set<IptvProvider>();
    public DbSet<LiveChannel> Channels => Set<LiveChannel>();
    public DbSet<Competition> Competitions => Set<Competition>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Fixture> Fixtures => Set<Fixture>();
    public DbSet<Broadcast> Broadcasts => Set<Broadcast>();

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
            entity.Property(x => x.ProtectedCredentials).IsRequired();
            entity.HasIndex(x => x.Name);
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
            entity.HasIndex(x => new { x.IsAvailable, x.Category, x.IsFavorite, x.Name });
            entity.HasIndex(x => new { x.IsAvailable, x.Language });
            entity.HasIndex(x => new { x.IsAvailable, x.Quality });
            entity.HasIndex(x => x.EpgChannelId);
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
