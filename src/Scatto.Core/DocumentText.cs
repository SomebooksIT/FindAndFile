using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Scatto.Core;

/// <param name="Cut">Vero se il documento continua.</param>
public sealed record ReadText(string Text, bool Cut);

/// <summary>Il testo di un documento, senza avviare Office: quello rifiuta di mostrare i file scaricati da internet.</summary>
public static partial class DocumentText
{
    internal const int Max = 100_000;

    /// <returns>Null se non è un documento con del testo.</returns>
    /// <exception cref="InvalidDataException">È danneggiato o protetto da password. Lo stesso vale per <see cref="XmlException"/>.</exception>
    public static ReadText? Read(string path, CancellationToken ct)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Action<ZipArchive, StringBuilder, CancellationToken>? office = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".docx" or ".docm" or ".dotx" => (zip, text, ct) => Paragraphs(Parts(zip, "word/document"), text, ct),
            ".pptx" or ".pptm" or ".ppsx" => (zip, text, ct) => Paragraphs(Parts(zip, "ppt/slides/slide"), text, ct),
            ".xlsx" or ".xlsm" or ".xltx" => Cells,
            _ => null,
        };
        if (office is null) return Plain(file);
        using var archive = new ZipArchive(file);
        var found = new StringBuilder();
        var broken = false;
        try { office(archive, found, ct); }
        catch (XmlException) when (found.Length > 0) { broken = true; } // danneggiato più avanti: l'inizio basta a riconoscerlo
        var cut = broken || found.Length >= Max;
        if (found.Length > Max) found.Length = Max;
        return new(found.ToString().TrimEnd(), cut);
    }

    static ReadText? Plain(Stream file)
    {
        var bytes = new byte[Max * 4];
        var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        var data = bytes.AsSpan(0, length);
        Encoding encoding = data.StartsWith(Encoding.Unicode.Preamble) ? Encoding.Unicode
            : data.StartsWith(Encoding.BigEndianUnicode.Preamble) ? Encoding.BigEndianUnicode : new UTF8Encoding(false, true);
        var text = new char[length];
        int count;
        try { count = encoding.GetDecoder().GetChars(data, text, flush: false); } // l'ultimo carattere può essere a metà
        catch (DecoderFallbackException) { count = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetChars(data, text); }
        var found = text.AsSpan(0, count).TrimStart('\uFEFF');
        foreach (var c in found)
            if (c < ' ' && c is not ('\t' or '\r' or '\n' or '\f' or '\e')) return null;
        return new(found[..Math.Min(found.Length, Max)].ToString(), found.Length > Max || length == bytes.Length);
    }

    /// <summary>Le parti numerate, in ordine: slide2 prima di slide10.</summary>
    static ZipArchiveEntry[] Parts(ZipArchive zip, string start)
    {
        ZipArchiveEntry[] parts = [.. from entry in zip.Entries
                                      let number = entry.FullName.StartsWith(start, StringComparison.OrdinalIgnoreCase) ? PartNumber().Match(entry.FullName, start.Length) : Match.Empty
                                      where number.Success && number.Index == start.Length
                                      orderby number.Groups[1].Length, number.Groups[1].Value
                                      select entry];
        return parts.Length > 0 ? parts : throw new InvalidDataException("Manca il contenuto");
    }

    [GeneratedRegex(@"\G(\d*)\.xml$", RegexOptions.IgnoreCase)] private static partial Regex PartNumber();

    static XmlReader Open(ZipArchiveEntry part) => XmlReader.Create(part.Open(),
        new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 50_000_000, CloseInput = true });

    static bool Starts(XmlReader xml, string name) => xml.NodeType == XmlNodeType.Element && xml.LocalName == name;
    static bool Ends(XmlReader xml, string name) => xml.LocalName == name && (xml.NodeType == XmlNodeType.EndElement || xml is { NodeType: XmlNodeType.Element, IsEmptyElement: true });

    /// <summary>Word e PowerPoint chiamano allo stesso modo testo (t), paragrafi (p) e tabelle (tr, tc).</summary>
    static void Paragraphs(ZipArchiveEntry[] parts, StringBuilder text, CancellationToken ct)
    {
        foreach (var part in parts)
        {
            if (text.Length > 0) text.Append('\n');
            using var xml = Open(part);
            var (inText, cells) = (false, 0);
            for (var more = xml.Read(); more && text.Length < Max;)
            {
                ct.ThrowIfCancellationRequested();
                if (Starts(xml, "Fallback") || Starts(xml, "pPr")) // la stessa casella di testo per i programmi vecchi; lo stile del paragrafo
                {
                    xml.Skip();
                    more = !xml.EOF;
                    continue;
                }
                if (Starts(xml, "t")) inText = true;
                if (Starts(xml, "tc")) cells++;
                if (Starts(xml, "tab") && !inText) text.Append('\t');
                if (Starts(xml, "br")) text.Append('\n');
                if (inText && xml.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace) text.Append(xml.Value);
                if (Ends(xml, "t")) inText = false;
                if (Ends(xml, "p")) text.Append(cells > 0 ? ' ' : '\n');
                if (Ends(xml, "tc"))
                {
                    cells--;
                    if (text.Length > 0 && text[^1] == ' ') text.Length--;
                    text.Append('\t');
                }
                if (Ends(xml, "tr")) text.Append('\n');
                more = xml.Read();
            }
        }
    }

    static void Cells(ZipArchive zip, StringBuilder text, CancellationToken ct)
    {
        var (shared, dates) = (SharedStrings(zip, ct), DateStyles(zip, ct));
        foreach (var sheet in Parts(zip, "xl/worksheets/sheet"))
        {
            if (text.Length > 0) text.Append('\n');
            using var xml = Open(sheet);
            var (type, isDate, column, written, value) = ("", false, 0, 0, new StringBuilder());
            var inValue = false;
            while (text.Length < Max && xml.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (Starts(xml, "row")) (column, written) = (0, 0);
                if (Starts(xml, "c"))
                {
                    column = Column(xml.GetAttribute("r")) is > 0 and var known ? known : column + 1;
                    type = xml.GetAttribute("t") ?? "";
                    isDate = int.TryParse(xml.GetAttribute("s"), out var style) && dates.Contains(style);
                    value.Clear();
                }
                if (Starts(xml, "v") || Starts(xml, "t")) inValue = true;
                if (inValue && xml.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace) value.Append(xml.Value);
                if (Ends(xml, "v") || Ends(xml, "t")) inValue = false;
                if (Ends(xml, "c") && value.Length > 0)
                {
                    if (written > 0) text.Append('\t', Math.Clamp(column - written, 1, 20));
                    text.Append(Shown(value.ToString()));
                    written = column;
                }
                if (Ends(xml, "row") && written > 0) text.Append('\n');
            }

            string Shown(string raw) => type switch
            {
                "s" => int.TryParse(raw, out var i) && i >= 0 && i < shared.Count ? shared[i] : "",
                "b" => raw == "1" ? T("VERO", "TRUE") : T("FALSO", "FALSE"),
                "" or "n" when double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) =>
                    isDate && number is >= 1 and < 2_958_466 ? Moment(DateTime.FromOADate(number))
                    : number.ToString("0.##########", Formats),
                _ => raw,
            };
        }
    }

    static string Moment(DateTime date) => date.TimeOfDay == default ? ShortDate(date) : $"{ShortDate(date)} {ShortTime(date)}";

    /// <summary>"C12" è la terza colonna.</summary>
    static int Column(string? cell)
    {
        var column = 0;
        foreach (var c in cell ?? "")
            if (c is >= 'A' and <= 'Z' && column < 20_000) column = column * 26 + c - 'A' + 1;
            else break;
        return column;
    }

    static List<string> SharedStrings(ZipArchive zip, CancellationToken ct)
    {
        const int enough = 20 * Max; // un foglio può usarle in qualunque ordine, ma non tutte
        var (strings, one, total, inText) = (new List<string>(), new StringBuilder(), 0, false);
        if (zip.GetEntry("xl/sharedStrings.xml") is not { } part) return strings;
        using var xml = Open(part);
        while (total < enough && xml.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (Starts(xml, "t")) inText = true;
            if (inText && xml.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace) one.Append(xml.Value);
            if (Ends(xml, "t")) inText = false;
            if (!Ends(xml, "si")) continue;
            strings.Add(one.ToString());
            total += one.Length + 1;
            one.Clear();
        }
        return strings;
    }

    /// <summary>In Excel una data è un numero: solo lo stile dice che va mostrata come data.</summary>
    static HashSet<int> DateStyles(ZipArchive zip, CancellationToken ct)
    {
        var (styles, formats, index, inCells) = (new HashSet<int>(), new HashSet<int>([.. Enumerable.Range(14, 9)]), 0, false);
        if (zip.GetEntry("xl/styles.xml") is not { } part) return styles;
        using var xml = Open(part);
        while (xml.Read())
        {
            ct.ThrowIfCancellationRequested();
            const int longest = 255; // il limite di Excel: oltre, è un file fatto apposta per bloccare chi lo legge
            if (Starts(xml, "numFmt") && int.TryParse(xml.GetAttribute("numFmtId"), out var id) && xml.GetAttribute("formatCode") is { Length: <= longest } code
                && Literals().Replace(code, "").AsSpan().IndexOfAny("dDyY") >= 0) formats.Add(id);
            if (Starts(xml, "cellXfs")) inCells = true;
            if (inCells && Starts(xml, "xf"))
            {
                if (int.TryParse(xml.GetAttribute("numFmtId"), out var format) && formats.Contains(format)) styles.Add(index);
                index++;
            }
            if (Ends(xml, "cellXfs")) break;
        }
        return styles;
    }

    [GeneratedRegex("""\[[^\]]*\]|"[^"]*"|\\.""")] private static partial Regex Literals();
}
