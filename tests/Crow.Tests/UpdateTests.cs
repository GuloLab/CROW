using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using Crow.Shell;
using Xunit;

namespace Crow.Tests;

/// <summary>Recherche et téléchargement d'une nouvelle version, sans réseau : réponses factices de GitHub.</summary>
public sealed class UpdateTests
{
    const string Abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"; // empreinte de « abc »
    static readonly DateOnly Monday = new(2026, 12, 21);
    static CancellationToken Cancel => TestContext.Current.CancellationToken;

    sealed class GitHub(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) { Requests.Add(request); return Task.FromResult(answer()); }
    }

    static GitHub Says(string body, HttpStatusCode code = HttpStatusCode.OK) => new(() => new(code) { Content = new StringContent(body) });

    static string Release(string tag = "v0.6.0", bool draft = false, bool preview = false, string name = "CROW-0.6.0.exe", string size = "3", string digest = "sha256:" + Abc) =>
        $$"""{"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(preview ? "true" : "false")}},"assets":[{"name":"SHA256SUMS.txt","size":81,"digest":null},{"name":"{{name}}","size":{{size}},"digest":"{{digest}}","browser_download_url":"https://exemple.invalid/x.exe"}]}""";

#if WINDOWS
    [Fact]
    public void The_checked_file_is_found_wherever_its_folder_points()
    {
        string folder = Directory.CreateTempSubdirectory("crow-").FullName, real = Directory.CreateDirectory(Path.Combine(folder, "vrai")).FullName, link = Path.Combine(folder, "lien");
        try
        {
            File.WriteAllText(Path.Combine(real, "a.exe"), "abc");
            using (var junction = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, real]) { CreateNoWindow = true, RedirectStandardOutput = true })!) junction.WaitForExit();
            using var file = File.OpenRead(Path.Combine(link, "a.exe"));
            Assert.Equal(Path.Combine(real, "a.exe"), Updates.PlaceOf(file), ignoreCase: true);
        }
        finally { Directory.Delete(link); Directory.Delete(folder, recursive: true); }
    }
#endif

    [Theory]
    [InlineData("v0.6.0", "0.6.0")]
    [InlineData("v0.5.10", "0.5.10")] // 10 vient après 9
    [InlineData("v0.5.9", null)]
    [InlineData("v0.5.8", null)]
    [InlineData("0.6.0", null)]
    [InlineData("v0.6", null)]
    [InlineData("v0.6.0-beta.1", null)]
    [InlineData("v0.6.0/../../autre", null)]
    [InlineData("v99999.0.0", null)]
    public void Only_a_newer_well_formed_number_is_offered(string tag, string? offered) => Assert.Equal(offered, Updates.Newer(Release(tag), "0.5.9"));

    [Fact]
    public void Drafts_and_previews_are_ignored()
    {
        Assert.Null(Updates.Newer(Release(draft: true), "0.5.9"));
        Assert.Null(Updates.Newer(Release(preview: true), "0.5.9"));
        Assert.Null(Updates.InstallerOf(Release(preview: true), "0.6.0"));
    }

    [Fact]
    public void The_address_is_never_taken_from_the_answer()
    {
        Assert.Equal(new Installer("https://github.com/GuloLab/CROW/releases/download/v0.6.0/CROW-0.6.0.exe", 3, Abc), Updates.InstallerOf(Release(), "0.6.0"));
        foreach (string json in new[] { Release("v0.7.0"), Release(name: "autre.exe"), Release(size: "0"), Release(size: "99999999999"), Release(digest: ""), Release(digest: "md5:00"), Release(digest: "sha256:" + Abc.ToUpperInvariant()) })
            Assert.Null(Updates.InstallerOf(json, "0.6.0"));
        Assert.Equal("https://github.com/GuloLab/CROW/releases/latest", Updates.PageOf("0.6.0/../x"));
    }

    [Fact]
    public async Task Nothing_is_asked_until_the_user_turns_it_on_then_once_a_day()
    {
        var settings = new Settings();
        var github = Says(Release());
        Task<string?> Start(DateOnly day) => Updates.AtStart(() => settings, s => settings = s, "0.5.9", day, github);

        Assert.Null(await Start(Monday));
        Assert.Empty(github.Requests);

        settings = settings with { CheckUpdates = true };
        Assert.Equal("0.6.0", await Start(Monday));
        Assert.Null(await Start(Monday));
        Assert.Equal("0.6.0", settings.UpdateFound); // reste proposée dans les réglages
        var request = Assert.Single(github.Requests);
        Assert.Equal("https://api.github.com/repos/GuloLab/CROW/releases/latest", request.RequestUri!.AbsoluteUri);
        Assert.Equal(["User-Agent"], request.Headers.Select(h => h.Key));
        Assert.Equal("CROW", request.Headers.UserAgent.ToString());

        Assert.Equal("0.6.0", await Start(Monday.AddDays(1)));
        Assert.Equal(2, github.Requests.Count);
    }

    [Fact]
    public async Task Without_connection_nothing_shows_and_turning_it_off_meanwhile_holds()
    {
        var settings = new Settings { CheckUpdates = true };
        Assert.Null(await Updates.AtStart(() => settings, s => settings = s, "0.5.9", Monday, new GitHub(() => throw new HttpRequestException("x"))));
        Assert.Equal(new Settings { CheckUpdates = true }, settings);

        Assert.Null(await Updates.AtStart(() => settings, s => settings = s, "0.5.9", Monday, new GitHub(() => { settings = settings with { CheckUpdates = false }; return new(HttpStatusCode.OK) { Content = new StringContent(Release()) }; })));
        Assert.Equal(new Settings(), settings);
    }

    [Theory]
    [InlineData("pas du JSON", HttpStatusCode.OK, "JsonReaderException")]
    [InlineData("[]", HttpStatusCode.OK, "InvalidOperationException")]
    [InlineData("{}", HttpStatusCode.OK, "KeyNotFoundException")]
    [InlineData("{}", HttpStatusCode.Forbidden, "HTTP 403")]
    [InlineData("{}", HttpStatusCode.NotFound, "HTTP 404")]
    public async Task A_bad_answer_is_explained(string body, HttpStatusCode code, string cause)
    {
        Assert.Contains(cause, (await Assert.ThrowsAsync<UpdateException>(() => Updates.Newer("0.5.9", Cancel, Says(body, code)))).Message);
        Assert.Contains(cause, (await Assert.ThrowsAsync<UpdateException>(() => Updates.Find("0.6.0", Cancel, Says(body, code)))).Message);
    }

    [Fact]
    public async Task An_endless_answer_is_cut() => await Assert.ThrowsAsync<UpdateException>(() => Updates.Newer("0.5.9", Cancel, Says(new string(' ', 2 << 20) + Release())));

    [Theory]
    [InlineData("abc", true)]
    [InlineData("abd", false)] // empreinte fausse
    [InlineData("ab", false)] // coupé
    [InlineData("abcd", false)] // trop long
    public async Task Only_the_published_file_is_accepted(string received, bool accepted)
    {
        var installer = new Installer("https://github.com/x", 3, Abc);
        var percents = new List<int>();
        using var target = new MemoryStream();
        async Task Get()
        {
            await Updates.Download(installer, target, percents.Add, Cancel, Says(received));
            target.Position = 0;
            await Updates.Check(installer, target, Cancel);
        }
        if (accepted) await Get(); else await Assert.ThrowsAsync<UpdateException>(Get);
        Assert.True(target.Length <= 3 && (!accepted || percents[^1] == 100));
    }

    /// <summary>Donne deux octets, puis la connexion tombe ou ne répond plus.</summary>
    sealed class Broken(Action atStall) : MemoryStream(Encoding.ASCII.GetBytes("ab"))
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (Position < Length) return Read(buffer.Span);
            atStall();
            await Task.Delay(Timeout.Infinite, cancel);
            return 0;
        }
    }

    [Fact]
    public async Task A_download_can_fail_or_be_cancelled()
    {
        var installer = new Installer("https://github.com/x", 3, Abc);
        Task Get(Action atStall, CancellationToken cancel) => Updates.Download(installer, new MemoryStream(), _ => { }, cancel, new GitHub(() => new(HttpStatusCode.OK) { Content = new StreamContent(new Broken(atStall)) }));
        await Assert.ThrowsAsync<UpdateException>(() => Get(() => throw new IOException("coupée"), Cancel));
        using var user = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Get(user.Cancel, user.Token));
    }

    [Fact]
    public void The_AppImage_is_found_by_its_own_name()
    {
        string json = Release(name: "CROW-0.6.0-x86_64.AppImage");
        Assert.Equal(new Installer("https://github.com/GuloLab/CROW/releases/download/v0.6.0/CROW-0.6.0-x86_64.AppImage", 3, Abc), Updates.InstallerOf(json, "0.6.0", Updates.AppImage));
        Assert.Null(Updates.InstallerOf(json, "0.6.0"));
        Assert.Null(Updates.InstallerOf(Release(), "0.6.0", Updates.AppImage));
    }

    [Theory]
    [InlineData("abc", true)]
    [InlineData("abd", false)]
    public async Task The_AppImage_is_replaced_only_by_the_published_file(string received, bool replaced)
    {
        string folder = Directory.CreateTempSubdirectory("crow-").FullName, appImage = Path.Combine(folder, "CROW.AppImage");
        try
        {
            File.WriteAllText(appImage, "old");
            int asked = 0;
            var github = new GitHub(() => new(HttpStatusCode.OK) { Content = new StringContent(asked++ == 0 ? Release(name: "CROW-0.6.0-x86_64.AppImage") : received) });
            var replace = Updates.ReplaceAppImage("0.6.0", appImage, _ => { }, () => { }, Cancel, github);
            if (replaced) await replace; else await Assert.ThrowsAsync<UpdateException>(() => replace);
            Assert.Equal(replaced ? received : "old", File.ReadAllText(appImage));
            Assert.Equal([appImage], Directory.GetFiles(folder)); // rien de laissé à côté
            if (replaced && !OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(appImage).HasFlag(UnixFileMode.UserExecute));
            Assert.Equal("https://github.com/GuloLab/CROW/releases/download/v0.6.0/CROW-0.6.0-x86_64.AppImage", github.Requests[^1].RequestUri!.ToString());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
