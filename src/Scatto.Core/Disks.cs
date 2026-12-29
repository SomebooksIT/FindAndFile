namespace Scatto.Core;

/// <summary>Lo spazio di un disco, in byte.</summary>
public sealed record DiskSpace(long Total, long Free)
{
    public long Used => Total - Free;
    public double UsedPercent => Total > 0 ? 100.0 * Used / Total : 0;
    /// <summary>La stessa soglia con cui Esplora file colora di rosso la barra.</summary>
    public bool AlmostFull => Free < Total / 10;

    public string Describe() => T(
        $"{Disks.Size(Used)} occupati · {Disks.Size(Free)} liberi · {Disks.Size(Total)} in tutto",
        $"{Disks.Size(Used)} used · {Disks.Size(Free)} free · {Disks.Size(Total)} in total");

    /// <summary>Null se il disco non risponde. Uno di rete scollegato può metterci molti secondi.</summary>
    public static DiskSpace? Read(string root)
    {
        try { return new DriveInfo(root) is { IsReady: true } drive ? new(drive.TotalSize, drive.AvailableFreeSpace) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>Che disco è, e che cosa ne dice Windows. I numeri sono quelli di MSFT_PhysicalDisk.</summary>
public sealed record DiskHealth(string Model, int MediaType, int Status)
{
    public bool IsAtRisk => Status is 1 or 2;

    public string Describe() => string.Join(" · ", new[]
    {
        Model,
        MediaType switch { 3 => T("disco rigido", "hard disk"), 4 => "SSD", _ => "" },
        Status switch
        {
            0 => T("Windows non segnala problemi", "Windows reports no problems"),
            1 => T("Windows segnala un possibile problema: fai subito una copia dei tuoi file su un altro disco", "Windows reports a possible problem: back up your files to another disk now"),
            2 => T("Windows segnala un guasto: fai subito una copia dei tuoi file su un altro disco", "Windows reports a failure: back up your files to another disk now"),
            _ => "",
        },
    }.Where(t => t.Length > 0));

    /// <summary>Per lettera. Mancano i dischi di rete e quelli di cui Windows non dice nulla.</summary>
    public static IReadOnlyDictionary<char, DiskHealth> ReadAll()
    {
        var found = new Dictionary<char, DiskHealth>();
        try
        {
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            dynamic windows = locator.ConnectServer(".", @"root\Microsoft\Windows\Storage");
            var disks = new Dictionary<string, DiskHealth>();
            foreach (var disk in windows.ExecQuery("SELECT * FROM MSFT_PhysicalDisk"))
                disks[Value(disk, "DeviceId")] = new(Value(disk, "FriendlyName").Trim(), int.Parse(Value(disk, "MediaType")), int.Parse(Value(disk, "HealthStatus")));
            foreach (var partition in windows.ExecQuery("SELECT * FROM MSFT_Partition"))
                if (int.TryParse(Value(partition, "DriveLetter"), out int letter) && letter > 0 && disks.TryGetValue(Value(partition, "DiskNumber"), out DiskHealth? health))
                    found[(char)letter] = health;
        }
        catch (Exception) { } // un'informazione in più, da un servizio di Windows che può mancare: qualunque guaio la toglie e basta
        return found;

        static string Value(dynamic row, string name) => Convert.ToString((object?)row.Properties_.Item(name).Value) ?? "";
    }
}

/// <summary>Una riga del grafico. Percent è rispetto alla riga più lunga; senza Path non si apre.</summary>
public sealed record FolderBar(string Name, string? Path, long Size, double Percent)
{
    public string SizeText => Disks.Size(Size);
}

public static class Disks
{
    internal static string Size(long bytes) => new Entry("", "", false, bytes, default, default).SizeText;

    /// <summary>Le cartelle più pesanti di un disco, e in fondo la somma delle altre. Vuoto se i pesi non si conoscono.</summary>
    public static IReadOnlyList<FolderBar> Heaviest(string root, IReadOnlyDictionary<string, long> sizes, long looseFiles, int max)
    {
        if (sizes.Count == 0) return [];
        var all = sizes.Select(s => new FolderBar(s.Key.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) ? T("Cestino", "Recycle Bin") : s.Key, System.IO.Path.Combine(root, s.Key), s.Value, 0))
            .Append(new(T("File fuori dalle cartelle", "Files outside folders"), root, looseFiles, 0))
            .Where(b => b.Size > 0).OrderByDescending(b => b.Size).ToArray();
        var rows = all.Take(max).ToList();
        if (all.Length > max) rows.Add(new(T("Tutto il resto", "Everything else"), null, all.Skip(max).Sum(b => b.Size), 0));
        var longest = rows.Select(r => r.Size).DefaultIfEmpty().Max();
        return [.. rows.Select(r => r with { Percent = 100.0 * r.Size / longest })];
    }

    /// <summary>I file nella cartella principale, che nessuna cartella conta: qui sta pagefile.sys, spesso di molti GB.</summary>
    public static long LooseFiles(string root)
    {
        try { return new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions { AttributesToSkip = 0 }).Where(f => !Entry.IsOnlineOnly(f.Attributes)).Sum(f => f.Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }
}
