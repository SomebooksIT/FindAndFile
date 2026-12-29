using System.Text.Json;

namespace Scatto.Core;

public sealed record TabState(string Left, string Right, bool RightVisible, bool RightActive);
public sealed record SessionState(IReadOnlyList<TabState> Tabs, int Active, IReadOnlyList<string> Favorites, bool GuideSeen = false,
    bool CheckUpdates = true, DateTime? LastCheck = null);

/// <summary>Schede e preferiti tra un avvio e l'altro.</summary>
public static class Session
{
    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FindAndFile", "session.json");

    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Un file danneggiato viene messo da parte come .bak e si riparte dai valori iniziali.</summary>
    public static SessionState Load(string file)
    {
        if (!File.Exists(file)) return Default();
        try
        {
            var state = JsonSerializer.Deserialize<SessionState>(ReadPatiently(file));
            if (state is { Tabs.Count: > 0, Favorites: not null } && state.Tabs.All(t => t is { Left: not null, Right: not null }))
                return state with { Active = state.Active >= 0 && state.Active < state.Tabs.Count ? state.Active : 0 };
        }
        catch (JsonException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Default(); }
        try { File.Copy(file, file + ".bak", overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // la copia non deve impedire l'avvio
        return Default();
    }

    /// <summary>Un antivirus o un backup possono bloccare il file per un attimo: partire dai valori iniziali cancellerebbe le schede.</summary>
    static string ReadPatiently(string file)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return File.ReadAllText(file); }
            catch (IOException) when (attempt < 10) { Thread.Sleep(50); }
        }
    }

    /// <summary>Scrive accanto e poi sostituisce: un'interruzione non lascia un file a metà.</summary>
    public static void Save(string file, SessionState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(state));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    static SessionState Default() => new([new(Home, Home, true, false)], 0,
    [
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Path.Combine(Home, "Downloads"),
    ]);
}
