using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using System.Threading.RateLimiting;
using Signal.Api.Endpoints;
using Signal.Api.Models.Sports;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Services.Authentication;
using Signal.Api.Services.Notifications;
using Signal.Api.Services.Providers;
using Signal.Api.Services.Sports;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
builder.Services.AddMemoryCache();
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.SectionName));
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddOptions<ForwardedHeadersOptions>().Configure<IConfiguration>((options, configuration) =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    var trustForwardedHeaders = configuration.GetValue<bool>("ReverseProxy:TrustForwardedHeaders")
        || string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_FORWARDEDHEADERS_ENABLED"), "true", StringComparison.OrdinalIgnoreCase);
    if (trustForwardedHeaders)
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    }
    foreach (var proxy in configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [])
        if (IPAddress.TryParse(proxy, out var address)) options.KnownProxies.Add(address);
});
var databasePath = builder.Configuration["Database:Path"] ?? builder.Configuration["SIGNAL_DB_PATH"] ?? Path.Combine(builder.Environment.ContentRootPath, "data", "signal.db");
var databaseDirectory = Path.GetDirectoryName(databasePath);
if (!string.IsNullOrEmpty(databaseDirectory)) Directory.CreateDirectory(databaseDirectory);
builder.Services.AddDbContext<SignalDbContext>(options => options.UseSqlite($"Data Source={databasePath}"));
var protectionKeysPath = Path.Combine(databaseDirectory ?? builder.Environment.ContentRootPath, Path.GetFileNameWithoutExtension(databasePath) + "-keys");
Directory.CreateDirectory(protectionKeysPath);
var dataProtection = builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(protectionKeysPath));
var applicationDiscriminator = builder.Configuration["DataProtection:ApplicationDiscriminator"];
if (!string.IsNullOrWhiteSpace(applicationDiscriminator)) dataProtection.SetApplicationName(applicationDiscriminator);
builder.Services.AddHttpClient("providers", client => client.Timeout = TimeSpan.FromSeconds(45))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate | System.Net.DecompressionMethods.Brotli })
    .RemoveAllLoggers();
builder.Services.AddHttpClient("sports", client => client.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate })
    .RemoveAllLoggers();
// XMLTV guides can be hundreds of megabytes, so they need a much longer
// timeout than the small provider API calls.
builder.Services.AddHttpClient("epg", client => client.Timeout = TimeSpan.FromMinutes(5))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate | System.Net.DecompressionMethods.Brotli })
    .RemoveAllLoggers();
builder.Services.Configure<SportsOptions>(builder.Configuration.GetSection(SportsOptions.SectionName));
builder.Services.Configure<NotificationOptions>(builder.Configuration.GetSection(NotificationOptions.SectionName));
builder.Services.AddIdentityCore<ApplicationUser>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 12;
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
})
    .AddRoles<IdentityRole>()
    .AddDefaultTokenProviders()
    .AddEntityFrameworkStores<SignalDbContext>()
    .AddSignInManager();
builder.Services.AddOptions<IdentityOptions>().Configure<IConfiguration>((options, configuration) =>
    options.SignIn.RequireConfirmedEmail = configuration.GetValue<bool>("Authentication:RequireEmailVerification"));
builder.Services.AddScoped<AuthTokenService>();
builder.Services.AddScoped<Signal.Api.Services.Providers.ProviderSyncService>();
builder.Services.AddSingleton<FootballDataApi>();
builder.Services.AddSingleton<TheSportsDbApi>();
builder.Services.AddSingleton<ISportsDataProvider, CompositeSportsDataProvider>();
builder.Services.AddSingleton<SportsBroadcastMatcher>();
builder.Services.AddScoped<IProviderEpgCatalog, ProviderEpgCatalog>();
builder.Services.AddScoped<SportsSyncService>();
builder.Services.AddHostedService<SportsSyncBackgroundService>();
builder.Services.AddScoped<IChannelEpgService, ChannelEpgService>();
builder.Services.AddSingleton<IPushNotificationService, PushNotificationService>();
builder.Services.AddHostedService<NotificationSchedulerBackgroundService>();
builder.Services.AddAuthentication("SignalBearer")
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, AccessTokenAuthenticationHandler>("SignalBearer", _ => { });
builder.Services.AddAuthorization();
builder.Services.AddOptions<Microsoft.AspNetCore.Authorization.AuthorizationOptions>().Configure<IConfiguration>((options, configuration) =>
{
    if (configuration.GetValue<bool>("Authentication:Enabled"))
        options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
});
var servesWebClient = Directory.Exists(Path.Combine(builder.Environment.ContentRootPath, "wwwroot"));
var app = builder.Build();
var authenticationEnabled = app.Configuration.GetValue<bool>("Authentication:Enabled");
var requireEmailVerification = app.Configuration.GetValue<bool>("Authentication:RequireEmailVerification");
var emailSettings = app.Configuration.GetSection(EmailOptions.SectionName).Get<EmailOptions>() ?? new EmailOptions();
if (authenticationEnabled && requireEmailVerification) EmailConfiguration.ValidateForVerification(emailSettings);
if (app.Environment.IsDevelopment()) app.MapOpenApi();
if (servesWebClient)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
    await db.Database.MigrateAsync();
    var unindexedChannels = await db.Channels.Include(channel => channel.Provider).Where(channel => channel.SearchText == "").ToListAsync();
    foreach (var channel in unindexedChannels)
        channel.SearchText = ChannelSearch.Normalize(string.Join(' ', new[] { channel.Name, channel.OriginalName, channel.Category, channel.ChannelNumber, channel.Provider.Name }.Where(value => !string.IsNullOrWhiteSpace(value))));
    if (unindexedChannels.Count > 0) await db.SaveChangesAsync();
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
    foreach (var role in new[] { "User", "Administrator" })
        if (!await roleManager.RoleExistsAsync(role)) await roleManager.CreateAsync(new IdentityRole(role));

    var localRegistrationEnabled = builder.Configuration.GetValue<bool>("Authentication:LocalRegistrationEnabled");
    var installation = await db.Installation.SingleOrDefaultAsync();
    if (installation is null)
    {
        installation = new InstallationSettings
        {
            Id = 1,
            Name = builder.Configuration["Installation:Name"] ?? "Signal",
            AuthenticationEnabled = authenticationEnabled,
            LocalRegistrationEnabled = localRegistrationEnabled,
            InitialAdminCreated = false,
            CreatedAtUtc = DateTime.UtcNow
        };
        db.Installation.Add(installation);
    }
    else
    {
        installation.AuthenticationEnabled = authenticationEnabled;
        installation.LocalRegistrationEnabled = localRegistrationEnabled;
    }
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
    var adminEmail = builder.Configuration["SIGNAL_ADMIN_EMAIL"]?.Trim();
    var adminPassword = builder.Configuration["SIGNAL_ADMIN_PASSWORD"];
    if (string.IsNullOrWhiteSpace(adminEmail) != string.IsNullOrWhiteSpace(adminPassword))
        throw new InvalidOperationException("Set both SIGNAL_ADMIN_EMAIL and SIGNAL_ADMIN_PASSWORD to use environment-based administrator bootstrap.");
    if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword))
    {
        var admin = await userManager.FindByEmailAsync(adminEmail);
        if (admin is null)
        {
            admin = new ApplicationUser { UserName = adminEmail, Email = adminEmail, EmailConfirmed = true };
            var created = await userManager.CreateAsync(admin, adminPassword);
            if (!created.Succeeded) throw new InvalidOperationException("The configured administrator could not be created. Check the password policy.");
        }
        if (!await userManager.IsInRoleAsync(admin, "Administrator")) await userManager.AddToRoleAsync(admin, "Administrator");
    }
    installation.InitialAdminCreated = (await userManager.GetUsersInRoleAsync("Administrator")).Count > 0;
    await db.SaveChangesAsync();
}
app.UseForwardedHeaders();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/api/v1/health", async (SignalDbContext db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "healthy" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable)).AllowAnonymous();
app.MapGet("/api/v1/installation", async (SignalDbContext db, CancellationToken cancellationToken) =>
{
    var installation = await db.Installation.AsNoTracking().SingleAsync(cancellationToken);
    return Results.Ok(new
    {
        name = installation.Name,
        authenticationEnabled = installation.AuthenticationEnabled,
        localRegistrationEnabled = installation.LocalRegistrationEnabled,
        initialAdminSetupRequired = installation.AuthenticationEnabled && !installation.InitialAdminCreated,
        emailVerificationRequired = requireEmailVerification
    });
}).AllowAnonymous();
app.MapAuthEndpoints();
app.MapProviderEndpoints(authenticationEnabled);
app.MapChannelEndpoints(authenticationEnabled);
app.MapSportsEndpoints(authenticationEnabled);
app.MapNotificationEndpoints(authenticationEnabled);
if (servesWebClient) app.MapFallbackToFile("index.html").AllowAnonymous();
app.Run();

public partial class Program;
