using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Scatto.Core;

public enum Certainty { Unknown, Likely, Sure }

/// <summary>Che cos'è un file e di quale programma.</summary>
/// <param name="Description">Quella scritta dentro il file.</param>
/// <param name="Reason">Perché si pensa a quel programma o, se non si sa, che cosa si sa comunque.</param>
public sealed record FileIdentity(string What, string? Description, string? Program, Certainty Certainty, string Reason, string? Maker)
{
    public string Describe()
    {
        var (program, reason) = (OneLine(Program), OneLine(Reason));
        var lines = new List<string> { T("Che cos'è: ", "What it is: ") + OneLine(What) };
        if (Description is not null) lines.Add(T("Descrizione scritta nel file: ", "Description in the file: ") + OneLine(Description));
        lines.Add(T("Programma: ", "Program: ") + Certainty switch
        {
            Certainty.Sure => T($"{program} (sicuro: {reason})", $"{program} (certain: {reason})"),
            Certainty.Likely => T($"{program} (probabile: {reason})", $"{program} (likely: {reason})"),
            _ => T("non lo so. ", "unknown. ") + reason,
        });
        if (Maker is not null) lines.Add(T("Produttore: ", "Made by: ") + OneLine(Maker));
        return string.Join("\n\n", lines);
    }

    /// <summary>Questi testi li scrive chi ha fatto il file: andando a capo potrebbero fingersi una nostra riga.</summary>
    static string OneLine(string? text)
    {
        var clean = string.Join(' ', string.Concat((text ?? "").Select(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? ' ' : c))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return clean.Length > 200 ? clean[..200] + "…" : clean;
    }
}

/// <param name="Programs">Le cartelle in cui si installano i programmi.</param>
/// <param name="Data">Le cartelle in cui i programmi tengono i loro dati.</param>
/// <param name="Shared">Altre cartelle che non sono mai di un solo programma.</param>
public sealed record ProgramAreas(string Windows, IReadOnlyList<string> Programs, IReadOnlyList<string> Data, string Temp, IReadOnlyList<string> Shared)
{
    public static ProgramAreas ThisPc()
    {
        static string Of(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);
        var (local, home) = (Of(Environment.SpecialFolder.LocalApplicationData), Of(Environment.SpecialFolder.UserProfile));
        return new(Of(Environment.SpecialFolder.Windows),
            [Of(Environment.SpecialFolder.ProgramFiles), Of(Environment.SpecialFolder.ProgramFilesX86), Of(Environment.SpecialFolder.CommonProgramFiles), Of(Environment.SpecialFolder.CommonProgramFilesX86), Path.Combine(local, "Programs")],
            [Of(Environment.SpecialFolder.CommonApplicationData), Of(Environment.SpecialFolder.ApplicationData), local, Path.Combine(home, "AppData", "LocalLow")],
            Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
            [Of(Environment.SpecialFolder.DesktopDirectory), Of(Environment.SpecialFolder.MyDocuments), Path.Combine(home, "Downloads")]);
    }
}

/// <summary>Windows non registra chi crea i file: si mettono insieme gli indizi, dal più forte, dicendo sempre quanto valgono.</summary>
/// <param name="storeName">Il nome di un'app dello Store dalla sua "famiglia", null se non è installata.</param>
public sealed class FileIdentifier(IReadOnlyList<InstalledProgram> installed, ProgramAreas areas, Func<string, string?> storeName)
{
    static readonly SecurityIdentifier TrustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    readonly string[] shared = [areas.Windows, .. areas.Programs, .. areas.Data, areas.Temp, .. areas.Shared];

    public static FileIdentifier ForThisPc(Func<string, string?> storeName) => new(InstalledProgram.All(), ProgramAreas.ThisPc(), storeName);

    /// <param name="typeName">Come Windows chiama questo tipo di file, per quelli che non conosciamo.</param>
    public FileIdentity Identify(string path, string typeName = "")
    {
        var readable = FileKinds.IsProgram(path) && !FileKinds.IsWindowsMemory(path) && FolderReader.FromPath(path) is { IsCloudOnly: false }; // aprire un file solo online lo scaricherebbe
        var version = readable ? VersionOf(path) : null;
        var (program, certainty, reason) = Sure(path) ?? Likely(path, version) ?? (null, Certainty.Unknown, Hint(path));
        return new(FileKinds.Describe(path) ?? (typeName.Length > 0 ? typeName : T("un file di un tipo che non conosco", "a file of an unknown type")),
            Text(version?.FileDescription), program, certainty, reason, readable ? Maker(path, version) : null);
    }

    (string?, Certainty, string)? Sure(string path)
    {
        if (FileKinds.IsWindowsMemory(path)) return ("Windows", Certainty.Sure, T("è un file che Windows crea e usa da solo", "Windows creates and uses this file by itself"));
        if (StoreFamily(path) is { } family && storeName(family) is { } app) return (app, Certainty.Sure, T("è un'app dello Store e questa è la sua cartella", "it is a Store app and this is its folder"));
        if (InFolderOf(path, declared: true) is { } name) return (name, Certainty.Sure, T("è nella sua cartella", "it is in its folder"));
        return StoreFamily(path) is null && IsProtected(path) ? ("Windows", Certainty.Sure, T("è un file protetto del sistema", "it is a protected system file")) : null;
    }

    string? InFolderOf(string path, bool declared) => installed.Where(p => p.Declared == declared).SelectMany(p => p.Folders.Select(folder => (p.Name, Folder: folder)))
            .Where(p => CloudFolders.IsInside(path, [p.Folder]) && !shared.Any(s => CloudFolders.IsInside(s, [p.Folder])) && !CloudFolders.IsInside(p.Folder, [areas.Windows]) && Path.GetPathRoot(p.Folder) != p.Folder)
            .OrderByDescending(p => p.Folder.Length).FirstOrDefault().Name; // a parità, il primo dell'elenco

    (string?, Certainty, string)? Likely(string path, FileVersionInfo? version)
    {
        (string?, Certainty, string)? own = Product(version) is { } product ? (product, Certainty.Likely, T("lo dice il file stesso", "the file itself says so")) : null;
        (string?, Certainty, string)? icon = InFolderOf(path, declared: false) is { } name ? (name, Certainty.Likely, T("la sua icona sta in questa cartella", "its icon is in this folder")) : null;
        // Un programma sa come si chiama; un componente porta spesso il nome di chi l'ha scritto, non di chi lo usa.
        return Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? own ?? icon ?? Near(path) ?? Named(path) : icon ?? Near(path) ?? Named(path) ?? own;
    }

    /// <summary>Il programma nella stessa cartella o in quelle sopra, senza mai uscire dalla cartella di quel programma.</summary>
    (string?, Certainty, string)? Near(string path)
    {
        if (Area(path) is not { } area) return null;
        for (var folder = Path.GetDirectoryName(path)!; folder.Length > area.Length; folder = Path.GetDirectoryName(folder)!)
        {
            string[] programs;
            try { programs = [.. Directory.EnumerateFiles(folder, "*.exe").Where(f => !Accessory(Path.GetFileName(f))).Take(50)]; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            if (programs.Select(f => Product(VersionOf(f))).OfType<string>().GroupBy(n => n).MaxBy(g => g.Count()) is { } most)
                return (most.Key, Certainty.Likely, T("è nella cartella in cui c'è questo programma", "it is in the folder where this program is"));
        }
        return null;
    }

    /// <summary>Accompagnano programmi di ogni genere: il loro nome non dice nulla.</summary>
    static bool Accessory(string name) => name.StartsWith("unins", StringComparison.OrdinalIgnoreCase) || name.Equals("createdump.exe", StringComparison.OrdinalIgnoreCase);

    static string? Product(FileVersionInfo? version) => Text(version?.ProductName) is { } name
        ? Plain(name) is var plain && plain.Contains("windows") && (plain.Contains("operatingsystem") || plain.Contains("sistemaoperativo")) ? "Windows" : name
        : null;

    /// <summary>Una cartella con il nome di un solo programma installato: "Audacity", o "Mozilla\Firefox".</summary>
    (string?, Certainty, string)? Named(string path)
    {
        var folders = Folders(path);
        foreach (var folder in new[] { string.Concat(folders.Take(2)), folders.FirstOrDefault() })
        {
            if (folder is null || Plain(folder) is not { Length: >= 3 } name) continue;
            var matches = installed.Where(p => IsNameOf(name, p)).Select(p => p.Name).Distinct().ToArray();
            if (matches is [var only]) return (only, Certainty.Likely, T("la cartella ha il suo nome", "the folder has its name"));
        }
        return null;
    }

    static bool IsNameOf(string folder, InstalledProgram program)
    {
        string[] words = [.. program.Name.Split(' ', '-', '_', '.', '(', ')').Select(Plain).Where(w => w.Length > 0)];
        for (var count = 1; count <= words.Length; count++)
            if (string.Concat(words.Take(count)) == folder)
                // "Mozilla" è chi lo fa, non il programma; in "Audacity 3.7" il resto è solo la versione
                return count == words.Length || char.IsDigit(words[count][0]) || !Plain(program.Publisher ?? "").StartsWith(folder);
        return false;
    }

    string Hint(string path)
    {
        if (CloudFolders.IsInside(path, [areas.Temp])) return T("È nella cartella dei file temporanei, dove scrivono tutti i programmi.", "It is in the temporary files folder, where every program writes.");
        return (StoreFamily(path) ?? Folders(path).FirstOrDefault()) is { } folder
            ? T($"È nella cartella {Quoted(folder)}, che di solito ha il nome del programma o di chi lo fa.", $"It is in the {Quoted(folder)} folder, which is usually named after the program or its maker.")
            : T("Windows non registra chi crea i file, e qui non ci sono indizi.", "Windows does not record who creates files, and there are no clues here.");
    }

    static string Maker(string path, FileVersionInfo? version)
    {
        var (signer, state) = Signature.Of(path);
        return state switch
        {
            // Microsoft firma i driver dopo averli provati, ma non li fa lei
            SignatureState.Valid when signer!.EndsWith("Compatibility Publisher") && Text(version?.CompanyName) is { } company => T($"{company} (firma verificata, di Microsoft)", $"{company} (signature verified, by Microsoft)"),
            SignatureState.Valid => T($"{signer} (firma verificata)", $"{signer} (signature verified)"),
            SignatureState.Broken => T($"{signer}. Attenzione: il file è stato modificato dopo la firma", $"{signer}. Warning: the file was changed after it was signed"),
            _ when IsProtected(path) => Text(version?.CompanyName) ?? "Microsoft",
            _ => Text(version?.CompanyName) is { } company ? T($"{company} (lo dichiara il file: non ho trovato una firma verificabile)", $"{company} (stated by the file: no signature could be verified)") : T("sconosciuto: non ho trovato una firma verificabile", "unknown: no signature could be verified"),
        };
    }

    /// <summary>La cartella dei programmi o dei dati che lo contiene, la più interna. Null fuori da quelle e tra i file temporanei.</summary>
    string? Area(string path) => CloudFolders.IsInside(path, [areas.Temp]) ? null
        : areas.Programs.Concat(areas.Data).Where(a => a.Length > 0 && CloudFolders.IsInside(path, [a])).MaxBy(a => a.Length);

    /// <summary>Le cartelle tra quella dei programmi o dei dati e il file.</summary>
    string[] Folders(string path) => Area(path) is { } area ? Path.GetRelativePath(area, path).Split('\\')[..^1] : [];

    /// <summary><c>Packages\Nome_autore</c> per i dati, <c>WindowsApps\Nome_1.0_x64__autore</c> per l'app.</summary>
    string? StoreFamily(string path) => Folders(path) switch
    {
        ["Packages", var family, ..] => family,
        ["WindowsApps", var full, ..] when full.Split('_') is { Length: > 2 } parts => $"{parts[0]}_{parts[^1]}",
        _ => null,
    };

    /// <summary>Solo Windows può creare file di questo proprietario.</summary>
    static bool IsProtected(string path)
    {
        try { return new FileInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && owner == TrustedInstaller; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivilegeNotHeldException or InvalidOperationException or NotSupportedException) { return false; } // in rete può mancare la risposta
    }

    static FileVersionInfo? VersionOf(string path)
    {
        try { return FileVersionInfo.GetVersionInfo(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    static string Plain(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
