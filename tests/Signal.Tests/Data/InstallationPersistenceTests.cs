using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Signal.Api.Data;

namespace Signal.Tests.Data;

public sealed class InstallationPersistenceTests
{
    [Fact]
    public async Task InstallationSettingsSurviveDbContextRestart()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"signal-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<SignalDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        try
        {
            await using (var firstRun = new SignalDbContext(options))
            {
                await firstRun.Database.EnsureCreatedAsync();
                firstRun.Installation.Add(new InstallationSettings { Id = 1, Name = "Persisted", CreatedAtUtc = DateTime.UtcNow });
                await firstRun.SaveChangesAsync();
            }

            await using var restarted = new SignalDbContext(options);
            var saved = await restarted.Installation.SingleAsync();
            Assert.Equal("Persisted", saved.Name);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-shm", "-wal" })
                if (File.Exists(databasePath + suffix)) File.Delete(databasePath + suffix);
        }
    }
}
