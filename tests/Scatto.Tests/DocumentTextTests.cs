using System.IO.Compression;
using System.Text;
using System.Xml;
using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class DocumentTextTests
{
    readonly TempFolder temp = new();
    [TestCleanup] public void Cleanup() => temp.Dispose();

    string Zip(string name, params (string Part, string Xml)[] parts)
    {
        var path = Path.Combine(temp.Path, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (part, xml) in parts)
        {
            using var writer = new StreamWriter(zip.CreateEntry(part).Open());
            writer.Write(xml);
        }
        return path;
    }

    string Word(string body) => Zip("a.docx", ("word/document.xml", $"""<w:document xmlns:w="w" xmlns:mc="mc"><w:body>{body}</w:body></w:document>"""));
    static ReadText? Read(string path) => DocumentText.Read(path, default);
    string Bytes(byte[] bytes) { var path = temp.File("a.txt"); File.WriteAllBytes(path, bytes); return path; }

    [TestMethod]
    public void WordHasParagraphsTabsAndTables() => Assert.AreEqual("Contratto di affitto\nuno\tdue\nA\tB\t\nfine", Read(Word(
        "<w:p><w:r><w:t>Contratto </w:t></w:r><w:r><w:t xml:space=\"preserve\">di affitto</w:t></w:r></w:p><w:p><w:r><w:t>uno</w:t><w:tab/><w:t>due</w:t></w:r></w:p>" +
        "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>A</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>B</w:t></w:r></w:p></w:tc></w:tr></w:tbl><w:p><w:r><w:t>fine</w:t></w:r></w:p>"))!.Text);

    /// <summary>Le caselle di testo sono scritte due volte; il testo eliminato e i codici dei campi non si vedono neanche in Word.</summary>
    [TestMethod]
    public void WordShowsOnlyWhatWordShows() => Assert.AreEqual("casella dopo", Read(Word(
        "<w:p><w:r><mc:AlternateContent><mc:Choice><w:t>casella</w:t></mc:Choice><mc:Fallback><w:t>casella</w:t></mc:Fallback></mc:AlternateContent>" +
        "<w:delText>via</w:delText><w:instrText>PAGE</w:instrText><w:t xml:space=\"preserve\"> dopo</w:t></w:r></w:p>"))!.Text);

    /// <summary>Un formato assurdo, fatto apposta, non deve tenere occupato il PC.</summary>
    [TestMethod]
    public void AnEndlessFormatIsSkipped()
    {
        var path = Zip("a.xlsx", ("xl/styles.xml", $"""<styleSheet><numFmts><numFmt numFmtId="170" formatCode="{new string('[', 600_000)}"/></numFmts></styleSheet>"""),
            ("xl/worksheets/sheet1.xml", "<worksheet><sheetData><row><c><v>10</v></c></row></sheetData></worksheet>"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.AreEqual("10", Read(path)!.Text);
        Assert.IsLessThan(1000, watch.ElapsedMilliseconds);
    }

    [TestMethod]
    public void ExcelHasValuesAsTheyAreRead()
    {
        var path = Zip("a.xlsx",
            ("xl/sharedStrings.xml", "<sst><si><t>Data</t></si><si><r><t>Impor</t></r><r><t>to</t></r></si></sst>"),
            ("xl/styles.xml", """<styleSheet><numFmts><numFmt numFmtId="170" formatCode="dd\-mmm"/><numFmt numFmtId="171" formatCode="[Red]0.00&quot; dy&quot;"/></numFmts><cellStyleXfs><xf numFmtId="14"/></cellStyleXfs><cellXfs><xf numFmtId="0"/><xf numFmtId="14"/><xf numFmtId="170"/><xf numFmtId="171"/></cellXfs></styleSheet>"""),
            ("xl/worksheets/sheet10.xml", "<worksheet><sheetData><row><c><v>10</v></c></row></sheetData></worksheet>"),
            ("xl/worksheets/sheet2.xml", """
                <worksheet><sheetData><row r="1"><c r="A1" t="s"><v>0</v></c><c r="C1" t="s"><v>1</v></c></row><row r="2"/>
                <row r="3"><c r="A3" s="1"><v>46385</v></c><c r="B3" s="2"><v>46385.5</v></c><c r="C3" s="3"><f>1+1</f><v>1234.5</v></c><c r="D3" t="inlineStr"><is><t>qui</t></is></c><c r="E3" t="b"><v>1</v></c></row></sheetData></worksheet>
                """));

        Assert.AreEqual("Data\t\tImporto\n29/12/2026\t29/12/2026 12:00\t1234,5\tqui\tVERO\n\n10", Read(path)!.Text);
    }

    [TestMethod]
    public void SlidesFollowTheirNumber() => Assert.AreEqual("due\n\ndieci", Read(Zip("a.pptx",
        ("ppt/slides/slide10.xml", """<p:sld xmlns:p="p" xmlns:a="a"><a:p><a:r><a:t>dieci</a:t></a:r></a:p></p:sld>"""),
        ("ppt/slides/slide2.xml", """<p:sld xmlns:p="p" xmlns:a="a"><a:p><a:r><a:t>due</a:t></a:r></a:p></p:sld>"""),
        ("ppt/slides/_rels/slide2.xml.rels", "<x/>")))!.Text);

    [TestMethod]
    [DataRow("utf-8", false)]
    [DataRow("utf-8", true)]
    [DataRow("utf-16", true)]
    [DataRow("utf-16BE", true)]
    [DataRow("windows-1252", false)]
    public void PlainTextKeepsItsAccents(string name, bool mark)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        Assert.AreEqual("perché €", Read(Bytes([.. mark ? encoding.GetPreamble() : [], .. encoding.GetBytes("perché €")]))!.Text);
    }

    [TestMethod]
    public void BinaryIsNotText()
    {
        Assert.IsNull(Read(Bytes([77, 90, 0, 1])));
        Assert.IsNull(Read(Bytes([65, 1, 2, 66])));
    }

    [TestMethod]
    public void LongTextIsCut()
    {
        var plain = Read(Bytes(Encoding.UTF8.GetBytes(new string('è', 300_000))))!;
        Assert.IsTrue(plain.Cut);
        Assert.AreEqual(new string('è', DocumentText.Max), plain.Text);
        var word = Read(Word(string.Concat(Enumerable.Repeat("<w:p><w:r><w:t>0123456789</w:t></w:r></w:p>", 20_000))))!;
        Assert.IsTrue(word.Cut);
        Assert.HasCount(DocumentText.Max, word.Text);
        Assert.IsFalse(Read(Bytes([]))!.Cut);
    }

    /// <summary>Le posizioni delle tabulazioni non sono tabulazioni.</summary>
    [TestMethod]
    public void TabStopsAreNotText() => Assert.AreEqual("uno", Read(Word(
        "<w:p><w:pPr><w:tabs><w:tab w:val=\"left\"/><w:tab w:val=\"right\"/></w:tabs></w:pPr><w:r><w:t>uno</w:t></w:r></w:p>"))!.Text);

    [TestMethod]
    public void ADocumentBrokenHalfwayShowsItsBeginning() =>
        Assert.AreEqual(new ReadText("inizio", true), Read(Word("<w:p><w:r><w:t>inizio</w:t></w:r></w:p><w:p><w:r><w:t>a & b</w:t></w:r></w:p>")));

    [TestMethod]
    public void DamagedDocumentsAreRejected()
    {
        var fake = Path.Combine(temp.Path, "password.docx");
        File.WriteAllBytes(fake, [0xD0, 0xCF, 0x11, 0xE0, 0, 0]); // così sono fatti quelli con password
        Assert.Throws<InvalidDataException>(() => Read(fake));
        Assert.Throws<InvalidDataException>(() => Read(Zip("vuoto.docx", ("altro.xml", "<x/>"))));
        Assert.Throws<XmlException>(() => Read(Zip("dtd.docx", ("word/document.xml", "<!DOCTYPE x [<!ENTITY a \"b\">]><x>&a;</x>"))));
    }
}
