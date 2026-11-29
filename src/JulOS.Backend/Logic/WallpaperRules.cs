namespace JulOS.Backend.Logic;

/// <summary>
/// Eigenes Hintergrundbild (docs/SHELL-UMBAU.md, Punkt 19). Der Server entschlüsselt das Bild nicht (keine Bildbibliothek, nichts anzugreifen): er erkennt PNG, JPEG und
/// WebP an den ersten Bytes (nicht am Namen und nicht am Typ, den der Browser behauptet) und begrenzt die Größe. Der Browser kodiert das Bild vor dem Hochladen neu und streift
/// dabei Metadaten ab; ein fehlerhaftes, aber richtig beginnendes Bild zeichnet der Browser einfach nicht, die Seite fällt dann auf den Hintergrund „scene“ zurück.
/// </summary>
public static class WallpaperRules
{
    public const int MaxBytes = 4 * 1024 * 1024;
    public const int MinBytes = 64;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Der Inhaltstyp nach der Signatur, oder null (zu klein, zu groß, etwas anderes).</summary>
    public static string? Detect(ReadOnlySpan<byte> data)
    {
        if (data.Length < MinBytes || data.Length > MaxBytes) return null;
        if (data.StartsWith(PngSignature)) return "image/png";
        if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "image/jpeg";
        if (data.StartsWith("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }
}
