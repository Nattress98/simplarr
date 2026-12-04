// Signal Sports Preferences: persisted per-user for TheSportsDB sport selections
(function () {
    function getStorageKey() { return 'signal.thesportsdb.sports' }
    function save(sports) {
        try {
            localStorage.setItem(getStorageKey(), JSON.stringify(sports))
        } catch (e) { console.warn('Failed to save sports preferences:', e) }
    }
    function load() {
        try {
            const stored = localStorage.getItem(getStorageKey())
            return stored ? JSON.parse(stored) : []
        } catch { return [] }
    }
    // Save default sports on first load
    const defaults = [
        'Soccer', 'Football', 'Basketball', 'Tennis', 'Golf', 'Motorsport', 'Formula 1',
        'Cricket', 'Rugby', 'Ice Hockey', 'Baseball', 'American Football', 'Boxing', 'MMA', 'NBA',
        'NFL', 'NHL', 'MLS', 'ATP', 'WTA', 'AFL', 'NRL', 'UFC', 'Premier League', 'Champions League',
        'Europa League', 'FA Cup', 'EPL', 'Serie A', 'La Liga', 'Bundesliga', 'Ligue 1'
    ]
    if (!localStorage.getItem(getStorageKey())) {
        save(defaults)
    }
    // Expose to global scope for App.tsx access
    window.SignalTheSportsDb = { save, load }
})();
