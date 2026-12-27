namespace Signal.Api.Services.Sports;

/// <summary>Configuration for sports fixture synchronisation and matching.</summary>
public sealed class SportsOptions
{
    public const string SectionName = "Sports";

    /// <summary>football-data.org API key. Without one the provider is disabled.</summary>
    public string? FootballDataApiKey { get; set; }

    /// <summary>Base address for the football-data.org API.</summary>
    public string FootballDataBaseUrl { get; set; } = "https://api.football-data.org";

    /// <summary>
    /// Whether TheSportsDB should supplement the primary provider with extra
    /// competitions and non-football sports. The primary provider always wins
    /// when both sources describe the same fixture.
    /// </summary>
    public bool TheSportsDbEnabled { get; set; } = true;

    /// <summary>TheSportsDB API key. The public test key is 123.</summary>
    public string TheSportsDbApiKey { get; set; } = "123";

    /// <summary>Base address for TheSportsDB.</summary>
    public string TheSportsDbBaseUrl { get; set; } = "https://www.thesportsdb.com";

    /// <summary>
    /// Non-football sports to import from TheSportsDB, in priority order. Golf
    /// and darts come first so they are still fetched if the shared free key
    /// rate-limits the sync part-way through the window.
    /// </summary>
    public string[] TheSportsDbSports { get; set; } =
    [
        "Golf", "Darts", "Motorsport", "Basketball", "American Football", "Baseball",
        "Ice Hockey", "Rugby", "Tennis", "Cricket", "Boxing", "Cycling"
    ];

    /// <summary>
    /// Extra soccer league ids to import from TheSportsDB. These cover European
    /// competitions and major cups that the primary football provider's free tier
    /// does not include.
    /// </summary>
    public string[] TheSportsDbLeagues { get; set; } =
    [
        "4482", // FA Cup
        "4481", // UEFA Europa League
        "5071", // UEFA Conference League
        "4570", // EFL Cup
        "4483", // Copa del Rey
        "4506", // Coppa Italia
        "4485", // DFB-Pokal
        "4484", // Coupe de France
        "4330", // Scottish Premiership
        "4338", // Belgian Pro League
        "4336", // Greek Super League
        "4399", // German 2. Bundesliga
        "4401", // French Ligue 2
        "4350", // Mexican Liga MX
        "4668"  // Saudi Pro League
    ];

    /// <summary>
    /// Maximum TheSportsDB requests per rolling minute. The free API key allows
    /// roughly 30, so the default leaves some headroom for other callers.
    /// </summary>
    public int TheSportsDbRequestsPerMinute { get; set; } = 25;

    /// <summary>
    /// How many times one sync waits out a TheSportsDB <c>Retry-After</c>
    /// cooldown before keeping partial results and skipping the rest. Bounds
    /// total wait time when the shared free key or IP is heavily throttled.
    /// </summary>
    public int TheSportsDbMaxRateLimitPauses { get; set; } = 3;

    /// <summary>How many TheSportsDB day requests may run in parallel.</summary>
    public int TheSportsDbConcurrency { get; set; } = 2;

    /// <summary>How often the background service synchronises fixtures.</summary>
    public int SyncIntervalHours { get; set; } = 6;

    /// <summary>How many days of fixtures to request ahead of today.</summary>
    public int DaysAhead { get; set; } = 7;

    /// <summary>How many days of fixtures to request behind today.</summary>
    public int DaysBehind { get; set; } = 1;

    /// <summary>Confidence at or above which a broadcast is an automatic association.</summary>
    public int AutoMatchThreshold { get; set; } = 90;

    /// <summary>Confidence at or above which a broadcast is stored as provisional.</summary>
    public int ProvisionalMatchThreshold { get; set; } = 75;

    /// <summary>
    /// Maximum number of guide lookups to run when a provider has no XMLTV guide
    /// and the sync falls back to per-channel short EPG. Zero (the default) queries
    /// every sports-like channel. Set a positive value to cap requests for slow or
    /// rate-limited providers.
    /// </summary>
    public int MaxEpgChannels { get; set; }

    /// <summary>How many short-EPG requests may run in parallel per provider.</summary>
    public int EpgRequestConcurrency { get; set; } = 8;

    /// <summary>Whether the background fixture synchroniser should run.</summary>
    public bool BackgroundSyncEnabled { get; set; } = true;
}
