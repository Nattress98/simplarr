namespace Signal.Api.Services.Sports;

/// <summary>Configuration for sports fixture synchronisation and matching.</summary>
public sealed class SportsOptions
{
    public const string SectionName = "Sports";

    /// <summary>football-data.org API key. Without one the provider is disabled.</summary>
    public string? FootballDataApiKey { get; set; }

    /// <summary>Base address for the football-data.org API.</summary>
    public string FootballDataBaseUrl { get; set; } = "https://api.football-data.org";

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
