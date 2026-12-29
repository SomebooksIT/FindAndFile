using Microsoft.Win32;

namespace Scatto.Core;

/// <summary>Un programma dell'elenco "App installate" di Windows.</summary>
/// <param name="Declared">Falso se la cartella è solo quella della sua icona: può essere di un altro programma.</param>
public sealed record InstalledProgram(string Name, IReadOnlyList<string> Folders, string? Publisher = null, bool Declared = true)
{
    /// <summary>Prima quelli che dichiarano la loro cartella, poi quelli di cui si ricava dall'icona o dal disinstallatore: un'app web usa quello di Chrome.</summary>
    public static IReadOnlyList<InstalledProgram> All()
    {
        var found = new List<InstalledProgram>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var name in list?.GetSubKeyNames() ?? [])
            {
                using var key = Open(list!, name);
                if (key?.GetValue("DisplayName") is not string { Length: > 0 } display) continue;
                var declared = Folder(key.GetValue("InstallLocation") as string);
                var folder = declared ?? FolderOf(key.GetValue("DisplayIcon") as string) ?? FolderOf(key.GetValue("UninstallString") as string);
                found.Add(new(display.Trim(), folder is null ? [] : [folder], key.GetValue("Publisher") as string, declared is not null));
            }
        }
        return [.. found.OrderByDescending(f => f.Declared).ThenBy(f => f.Name.Length)];
    }

    static RegistryKey? Open(RegistryKey list, string name)
    {
        try { return list.OpenSubKey(name); }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    static string? Folder(string? text)
    {
        text = text?.Trim().Trim('"').TrimEnd('\\');
        return !string.IsNullOrEmpty(text) && Path.IsPathFullyQualified(text + '\\') && !text.Contains('"') ? text + '\\' : null;
    }

    /// <summary>Da <c>"C:\X\a.exe" /S</c> o <c>C:\X\a.exe,0</c>.</summary>
    static string? FolderOf(string? command)
    {
        if (command is null) return null;
        var end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        var file = end < 0 ? command.Split(',')[0] : command[..(end + 4)];
        return Folder(Path.GetDirectoryName(file.Trim().Trim('"')));
    }
}
