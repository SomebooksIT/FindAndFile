using System.IO;

namespace Scatto;

/// <summary>Una voce della barra laterale.</summary>
sealed record Place(string Path, string Name, string Glyph)
{
    public static Place Favorite(string path) =>
        new(path, System.IO.Path.GetFileName(path) is { Length: > 0 } name ? name : path, "\uE8B7");

    /// <summary>I dischi collegati. Quelli di rete non si interrogano: se scollegati risponderebbero dopo molti secondi.</summary>
    public static Task<Place[]> DrivesAsync() => Task.Run(() => DriveInfo.GetDrives()
        .Where(d => d.DriveType == DriveType.Network || d.IsReady)
        .Select(d =>
        {
            var letter = d.Name.TrimEnd('\\');
            return d.DriveType switch
            {
                DriveType.Network => new Place(d.Name, T($"Rete ({letter})", $"Network drive ({letter})"), "\uE969"),
                DriveType.Removable => new Place(d.Name, Label(d, T("Disco USB", "USB drive"), letter), "\uE88E"),
                _ => new Place(d.Name, Label(d, T("Disco locale", "Local Disk"), letter), "\uEDA2"),
            };
        }).ToArray());

    static string Label(DriveInfo drive, string fallback, string letter)
    {
        try { return $"{(drive.VolumeLabel is { Length: > 0 } label ? label : fallback)} ({letter})"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"{fallback} ({letter})"; } // tolto in questo momento, o protetto
    }
}
