using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Scatto.Core;

namespace Scatto.Tests;

/// <summary>GitHub per finta: nessun test usa la rete.</summary>
sealed class FakeGitHub : HttpMessageHandler
{
    public const string Setup = "https://github.com/SomebooksIT/FindAndFile/releases/download/v1.2.0/FindAndFile-Setup.exe";
    public byte[] File { get; set; } = [.. Enumerable.Range(0, 200_000).Select(i => (byte)i)];
    public string Json { get; set; }
    public HttpStatusCode Code { get; set; } = HttpStatusCode.OK;
    public TaskCompletionSource? Wait { get; set; }
    public List<HttpRequestMessage> Requests { get; } = [];

    public FakeGitHub(string tag = "v1.2.0", string url = Setup) =>
        Json = $$"""{"tag_name":"{{tag}}","assets":[{"name":"altro.zip","size":1,"digest":null,"browser_download_url":"https://github.com/x"},{"name":"FindAndFile-Setup.exe","size":{{File.Length}},"digest":"sha256:{{Convert.ToHexStringLower(SHA256.HashData(File))}}","browser_download_url":"{{url}}"}]}""";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        if (Wait is not null && request.RequestUri!.Host == "api.github.com") await Wait.Task;
        return new(Code) { Content = request.RequestUri!.Host == "api.github.com" ? new StringContent(Json) : new ByteArrayContent(File) };
    }
}

[TestClass]
public class UpdatesTests
{
    readonly TempFolder temp = new();
    [TestCleanup] public void Cleanup() => temp.Dispose();

    string Folder => Path.Combine(temp.Path, "aggiornamento");
    Updates For(FakeGitHub github, string current = "1.1.0.0") => new(new HttpClient(github), Version.Parse(current), Folder);

    [TestMethod]
    [DataRow("v1.2.0", "1.1.0.0", true)]
    [DataRow("v1.10.0", "1.9.0.0", true)]
    [DataRow("v1.2.0", "1.2.0.0", false)]
    [DataRow("v1.2.0", "1.3.0.0", false)]
    public async Task OnlyANewerVersionCounts(string tag, string current, bool found) =>
        Assert.AreEqual(found, await For(new(tag), current).CheckAsync(default) is not null);

    [TestMethod]
    public async Task TheRequestSaysNothingAboutTheUser()
    {
        var github = new FakeGitHub();
        await For(github).CheckAsync(default);
        var request = github.Requests.Single();
        Assert.AreEqual("https://api.github.com/repos/SomebooksIT/FindAndFile/releases/latest", request.RequestUri!.ToString());
        Assert.AreEqual("FindAndFile", request.Headers.UserAgent.ToString());
    }

    [TestMethod]
    public async Task AReleaseItCannotReadIsNotTheLatestVersion()
    {
        Task Fails(FakeGitHub github) => Assert.ThrowsExactlyAsync<HttpRequestException>(() => For(github).CheckAsync(default));
        await Fails(new(url: "https://example.com/FindAndFile-Setup.exe")); // solo dal nostro progetto
        await Fails(new("prova"));
        await Fails(new() { Json = """{"tag_name":"v9.0.0","assets":[]}""" });
        await Fails(new() { Json = """{"tag_name":"v9.0.0","assets":[{"name":"FindAndFile-Setup.exe","size":5,"digest":null,"browser_download_url":"https://github.com/SomebooksIT/FindAndFile/releases/download/v9/FindAndFile-Setup.exe"}]}""" });
        await Fails(new() { Json = "[]" });
        await Fails(new() { Json = "<html>" });
    }

    [TestMethod]
    public async Task AProblemOnGitHubIsNotAnAnswer() =>
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => For(new() { Code = HttpStatusCode.Forbidden }).CheckAsync(default));

    [TestMethod]
    public async Task DownloadsTheWholeFile()
    {
        var github = new FakeGitHub();
        var updates = For(github);
        var steps = new List<int>();
        var file = await updates.DownloadAsync((await updates.CheckAsync(default))!, new Now(steps), default);
        CollectionAssert.AreEqual(github.File, File.ReadAllBytes(file));
        Assert.AreEqual("FindAndFile-Setup.exe", Path.GetFileName(file));
        Assert.AreEqual(100, steps[^1]);
        CollectionAssert.AreEqual(steps.Distinct().Order().ToArray(), steps);

        await updates.CheckAsync(default);
        Assert.IsFalse(File.Exists(file), "il controllo dopo toglie il file già usato");
    }

    [TestMethod]
    [DataRow(100_000)] // interrotto
    [DataRow(200_000)] // alterato
    [DataRow(300_000)] // troppo lungo
    public async Task ADamagedFileIsThrownAway(int size)
    {
        var github = new FakeGitHub();
        var updates = For(github);
        var release = (await updates.CheckAsync(default))!;
        github.File = new byte[size];
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => updates.DownloadAsync(release, new Now([]), default));
        Assert.IsFalse(Directory.Exists(Folder) && Directory.GetFiles(Folder).Length > 0);
    }

    sealed class Now(List<int> steps) : IProgress<int> { public void Report(int value) => steps.Add(value); }
}
