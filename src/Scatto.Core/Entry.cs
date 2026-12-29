using System.Globalization;

namespace Scatto.Core;

/// <summary>Un file o una cartella. Size di una cartella è il suo peso, negativo se non si conosce.</summary>
public sealed record Entry(string Path, string Name, bool IsFolder, long Size, DateTime Modified, FileAttributes Attributes)
{
    // Offline, RecallOnOpen, RecallOnDataAccess: aprirne il contenuto lo scaricherebbe.
    const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    /// <summary>Il peso di una cartella che contiene solo file online.</summary>
    public const long OnlyOnline = -2;

    public bool IsHidden => (Attributes & FileAttributes.Hidden) != 0;
    public bool IsCloudOnly => IsOnlineOnly(Attributes);
    internal static bool IsOnlineOnly(FileAttributes attributes) => (attributes & CloudOnly) != 0;
    public string Extension => IsFolder ? "" : System.IO.Path.GetExtension(Name);

    public string SizeText
    {
        get
        {
            if (IsFolder && Size < 0) return Size == OnlyOnline ? T("solo online", "online only") : "";
            if (Size < 1024) return T($"{Size} byte", Size == 1 ? "1 byte" : $"{Size} bytes");
            double value = Size;
            var unit = -1;
            while (value >= 1024 && unit < 4) { value /= 1024; unit++; }
            return value.ToString(value < 10 ? "0.#" : "0", Formats) + " " + "KMGTP"[unit] + "B";
        }
    }

    public string DateText(DateTime now) =>
        Modified == default ? ""
        : Modified.Date == now.Date ? T("oggi ", "today ") + ShortTime(Modified)
        : Modified.Date == now.Date.AddDays(-1) ? T("ieri ", "yesterday ") + ShortTime(Modified)
        : ShortDate(Modified);
}
