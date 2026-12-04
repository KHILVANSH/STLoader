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
        new("Mesh", "Drifting Gradient Mesh", "Slow multi-blob hue & position drift (8s)", 8.0),
        new("Starfield", "Dim Parallax Starfield", "Three depth layers with slow lateral drift", 6.0),
        new("Scanline", "Scanline Sweep", "Subtle CRT scanline sweep top-to-bottom (4s)", 4.0),
        new("RainOnGlass", "Rain on Glass", "Soft sliding & merging glass droplets", 4.5),
        new("Bokeh", "Bokeh Dust Motes", "12 luminous motes with sinusoidal float", 6.0),
        new("IsometricGrid", "Isometric Grid Pulse", "Highlight wave crossing the diamond lattice", 4.5),
        new("Aurora", "Aurora Bands", "Two soft ribbons with slow vertical shear", 6.0),
        new("Topographic", "Topographic Contours", "Concentric elevation lines breathing outward", 5.5),
        new("FilmGrain", "Film Grain + Vignette", "Static film grain with 6s breathing vignette", 6.0),
        new("HexLattice", "Hex Lattice Travel", "Soft highlight pulse walking hex to hex", 5.0),
        new("InkBloom", "Ink Bloom", "Radial ink bleed ripples (5s, high Light contrast)", 5.0),
        new("VinylGroove", "Vinyl Groove Rotation", "33⅓ RPM edge-cropped platter groove sheen", 1.8),
        new("Waves", "Layered Waves", "Classic gentle translucent wave ribbons", 6.0),
        new("Static", "Calm Static", "Zero animation motion — quiet surface tint", 0.0, IsAnimated: false)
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
