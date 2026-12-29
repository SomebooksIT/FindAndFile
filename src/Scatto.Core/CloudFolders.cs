using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Scatto.Core;

/// <summary>Le cartelle in cui leggere un file può scaricarlo: OneDrive e gli altri servizi registrati in Windows.</summary>
public static class CloudFolders
{
    /// <summary>Tutte quelle conosciute; compresa <paramref name="folder"/> stessa, se è sincronizzata.</summary>
    public static IReadOnlyList<string> Roots(string folder)
    {
        var folders = new List<string?>();
        if (IsSynchronised(folder)) folders.Add(folder);
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }) folders.Add(Environment.GetEnvironmentVariable(name));
        using (var services = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager"))
            foreach (var service in services?.GetSubKeyNames() ?? [])
                try
                {
                    using var users = services!.OpenSubKey(service + @"\UserSyncRoots");
                    foreach (var user in users?.GetValueNames() ?? []) folders.Add(users!.GetValue(user) as string);
                }
                catch (SecurityException) { } // servizio di un altro utente del PC: lo trova la ricerca qui sotto

        // Le cartelle degli altri utenti, se si possono leggere, non sono nel registro visibile: si chiede a Windows.
        // ponytail: solo nei profili e alla radice dei dischi; altrove un OneDrive altrui spostato non si riconosce.
        var usersFolder = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!;
        var parents = Subfolders(usersFolder).Concat(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => d.Name));
        folders.AddRange(parents.SelectMany(Subfolders).Where(IsSynchronised));

        return WithRealPaths(folders.OfType<string>().Where(f => f.Length > 0));
    }

    static string[] Subfolders(string folder)
    {
        try { return Directory.GetDirectories(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Vero se la cartella è dentro uno spazio sincronizzato, secondo Windows.</summary>
    internal static bool IsSynchronised(string folder)
    {
        const int moreData = unchecked((int)0x800700EA);
        return CfGetSyncRootInfoByPath(folder, 0, new byte[64], 64, out _) is 0 or moreData;
    }

    /// <summary>Nel dubbio valgono sia il percorso dichiarato sia quello reale.</summary>
    // Due grafie dello stesso percorso restano entrambe: rg.exe non riconosce le lettere accentate con maiuscole diverse.
    internal static IReadOnlyList<string> WithRealPaths(IEnumerable<string> folders) => [.. folders.SelectMany(WithRealPath).Distinct()];

    static IEnumerable<string> WithRealPath(string folder)
    {
        folder = folder.TrimEnd('\\');
        string? real = null;
        try { real = RealPath(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return real is null ? [folder] : [folder, real];
    }

    public static bool IsInside(string path, IReadOnlyList<string> roots) => roots.Any(root =>
        (path.TrimEnd('\\') + '\\').StartsWith(root.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase));

    /// <summary>Il percorso senza giunzioni, collegamenti e dischi fittizi. In rete resta quello dato.</summary>
    public static string RealPath(string folder)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x0200_0000; // l'ultimo serve ad aprire una cartella
        const string longPrefix = @"\\?\";
        var isDrive = folder.Length > 2 && folder[1] == ':';
        using var handle = CreateFile(isDrive ? longPrefix + folder : folder, 0, shareAll, 0, openExisting, backupSemantics, 0);
        if (handle.IsInvalid)
        {
            const int fileNotFound = 2, pathNotFound = 3, accessDenied = 5;
            var error = Marshal.GetLastWin32Error();
            throw error switch
            {
                fileNotFound or pathNotFound => new DirectoryNotFoundException(folder),
                accessDenied => new UnauthorizedAccessException(folder),
                _ => new IOException(new Win32Exception(error).Message),
            };
        }
        var buffer = new char[32768];
        var length = (int)GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        var real = new string(buffer, 0, Math.Min(length, buffer.Length));
        return real.Length > 6 && real.StartsWith(longPrefix) && real[5] == ':' ? real[longPrefix.Length..] : folder;
    }

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
    static extern int CfGetSyncRootInfoByPath(string path, int infoClass, [Out] byte[] info, uint length, out uint returned);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
