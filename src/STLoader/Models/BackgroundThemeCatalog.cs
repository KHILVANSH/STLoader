namespace STLoader.Models;

/// <summary>
/// Metadata describing a built-in STLoader animated background theme.
/// </summary>
public sealed record BackgroundThemeDefinition(
    string Key,
    string DisplayName,
    string Description,
    double LoopSeconds,
    bool IsAnimated = true);

/// <summary>
/// Canonical catalog of all animated and static background themes available in Settings -> Appearance.
/// </summary>
public static class BackgroundThemeCatalog
{
    public static IReadOnlyList<BackgroundThemeDefinition> All { get; } =
    [
        new("Mesh", "Drifting Gradient Mesh", "Slow shifting color blobs", 8.0),
        new("Starfield", "Dim Parallax Starfield", "Three-layer lateral star drift", 6.0),
        new("Scanline", "Scanline Sweep", "Horizontal scanline sweep", 4.0),
        new("RainOnGlass", "Rain on Glass", "Sliding droplets across glass", 4.5),
        new("Bokeh", "Bokeh Dust Motes", "Floating ambient motes", 6.0),
        new("IsometricGrid", "Isometric Grid Pulse", "Highlight wave across lattice", 4.5),
        new("Aurora", "Aurora Bands", "Layered gradient ribbons", 6.0),
        new("Topographic", "Topographic Contours", "Outward breathing elevation rings", 5.5),
        new("FilmGrain", "Film Grain + Vignette", "Fine grain with breathing edge shadow", 6.0),
        new("HexLattice", "Hex Lattice Travel", "Stepping highlight across hex grid", 5.0),
        new("InkBloom", "Ink Bloom", "Expanding radial ink wash", 5.0),
        new("VinylGroove", "Vinyl Groove Rotation", "Rotating platter groove sheen", 1.8),
        new("Waves", "Layered Waves", "Translucent drifting curves", 6.0),
        new("Static", "Calm Static", "Quiet background wash", 0.0, IsAnimated: false)
    ];

    /// <summary>
    /// Normalizes a persisted or alias theme name into a canonical catalog key (defaults to Waves).
    /// </summary>
    public static string NormalizeKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Waves";

        var trimmed = raw.Trim();
        var match = All.FirstOrDefault(t =>
            t.Key.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
            t.DisplayName.Equals(trimmed, StringComparison.OrdinalIgnoreCase));

        return match?.Key ?? "Waves";
    }
}
