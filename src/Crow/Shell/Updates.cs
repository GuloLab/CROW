using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crow.Resources;

namespace Crow.Shell;

public sealed partial record Settings
{
    /// <summary>Chercher une nouvelle version au lancement : jamais sans que l'utilisateur l'ait demandé.</summary>
    public bool CheckUpdates { get; init; }

    /// <summary>Jour de la dernière réponse de GitHub à la vérification du lancement.</summary>
    public DateOnly? UpdateChecked { get; init; }

    /// <summary>Dernière version trouvée.</summary>
    public string? UpdateFound { get; init; }
}

/// <summary>Son message s'affiche tel quel.</summary>
public sealed class UpdateException(string message, Exception? cause = null) : Exception(message, cause);

/// <param name="Sha256">Empreinte calculée par GitHub à la publication, en minuscules.</param>
public sealed record Installer(string Address, long Size, string Sha256);

/// <summary>Versions de CROW publiées sur GitHub : les chercher, puis installer celle que l'utilisateur accepte. Seul code réseau de CROW.</summary>
public static partial class Updates
{
    const string Page = "https://github.com/GuloLab/CROW/releases", Api = "https://api.github.com/repos/GuloLab/CROW/releases";
    const int MaxAnswer = 1 << 20, MaxInstaller = 300 << 20;

    /// <summary>Numéro de ce programme.</summary>
    public static string Current { get; } = typeof(Updates).Assembly.GetName().Version!.ToString(3);

    /// <summary>Faux pour une compilation de développement : l'installeur ne remplacerait pas ce programme-là.</summary>
    public static bool IsInstalled { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"))
        && Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CROW"), StringComparison.OrdinalIgnoreCase);

    /// <summary>Version trouvée plus tôt et pas encore installée.</summary>
    public static string? Waiting(Settings settings) => IsNewer(settings.UpdateFound, Current) ? settings.UpdateFound : null;

    public static string PageOf(string? version) => IsVersion(version) ? $"{Page}/tag/v{version}" : $"{Page}/latest";

    /// <summary>Seule cette forme est admise : le numéro finit dans une adresse et dans un nom de fichier.</summary>
    public static bool IsVersion(string? text) => text is not null && Number().IsMatch(text);

    public static bool IsNewer(string? version, string current) => IsVersion(version) && Version.Parse(version!) > Version.Parse(current);

    /// <returns>La version plus récente, ou null si « current » est la dernière.</returns>
    /// <exception cref="UpdateException" />
    public static async Task<string?> Newer(string current, CancellationToken cancel = default, HttpMessageHandler? handler = null)
    {
        using var client = Client(handler);
        return await Network(async () => Newer(await client.GetStringAsync($"{Api}/latest", cancel), current), cancel);
    }

    /// <summary>Vérification du lancement : au plus une réponse par jour, et rien à l'écran en cas d'échec.</summary>
    /// <returns>La version plus récente qui vient d'être trouvée.</returns>
    public static async Task<string?> AtStart(Func<Settings> settings, Action<Settings> save, string current, DateOnly today, HttpMessageHandler? handler = null)
    {
        if (!settings().CheckUpdates || settings().UpdateChecked == today) return null;
        try
        {
            string? newer = await Newer(current, default, handler);
            if (!settings().CheckUpdates) return null; // coupée pendant la réponse
            save(settings() with { UpdateChecked = today, UpdateFound = newer });
            return newer;
        }
        catch (UpdateException e) { Log.Error("Recherche d'une nouvelle version", e); return null; }
    }

    /// <summary>Télécharge, contrôle et lance l'installeur. Une installation réussie ferme CROW : cette méthode ne se termine que par une exception.</summary>
    /// <param name="ready">Appelée une fois le fichier contrôlé, juste avant de lancer l'installeur. Peut lever <see cref="UpdateException"/>.</param>
    /// <exception cref="UpdateException" />
    /// <exception cref="OperationCanceledException" />
    public static async Task Install(string version, string folder, Action<int> percent, Action ready, CancellationToken cancel)
    {
        string path = Path.Combine(folder, "CROW-installation.exe");
        try
        {
            var installer = await Find(version, cancel);
            Directory.CreateDirectory(folder);
            using (var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) await Download(installer, target, percent, cancel);
            // Gardé ouvert du contrôle à la fin de l'installation : personne ne peut remplacer le fichier entre les deux.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            await Check(installer, file, cancel);
            string held = PlaceOf(file);
            ready();
            Log.Info($"Mise à jour : {Current} vers {version}");
            // Hors du fil d'interface : Windows attend ici la réponse à sa demande d'autorisation.
            using var setup = await Task.Run(() => Process.Start(new ProcessStartInfo(held, "/SILENT /SUPPRESSMSGBOXES /NORESTART /reopen") { UseShellExecute = true }));
            await (setup?.WaitForExitAsync(CancellationToken.None) ?? Task.CompletedTask);
            Log.Info($"Mise à jour : installeur terminé, code {setup?.ExitCode}");
            throw new UpdateException(Strings.UpdateNotDone);
        }
        catch (System.ComponentModel.Win32Exception e) { throw new UpdateException(e.NativeErrorCode == 1223 ? Strings.UpdateRefused : Strings.UpdateNotDone, e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new UpdateException(Strings.UpdateNotWritten, e); }
        finally { try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } } // le dossier est vidé au prochain lancement
    }

    /// <summary>Où se trouve vraiment un fichier ouvert, jonctions suivies : c'est lui qui est lancé, où que mène ensuite son chemin.</summary>
    internal static string PlaceOf(FileStream file)
    {
#if WINDOWS
        Span<char> name = new char[32768];
        uint length = Windows.Win32.PInvoke.GetFinalPathNameByHandle(file.SafeFileHandle, name, 0);
        if (length == 0 || length >= name.Length) throw new IOException("Emplacement inconnu.", System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
        string place = name[..(int)length].ToString();
        return place.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + place[8..] : place.StartsWith(@"\\?\", StringComparison.Ordinal) ? place[4..] : place; // un programme ne se lance pas par « \\?\ »
#else
        return file.Name;
#endif
    }

    /// <summary>Linux : remplace l'AppImage par celle de la nouvelle version, contrôlée avant. Le fichier en cours d'usage reste lisible jusqu'à l'arrêt de CROW.</summary>
    /// <param name="ready">Appelée une fois le fichier contrôlé, juste avant le remplacement. Peut lever <see cref="UpdateException"/>.</param>
    /// <exception cref="UpdateException" />
    /// <exception cref="OperationCanceledException" />
    public static async Task ReplaceAppImage(string version, string appImage, Action<int> percent, Action ready, CancellationToken cancel, HttpMessageHandler? handler = null)
    {
        string path = appImage + ".nouvelle"; // même dossier : le remplacement est un simple renommage
        try
        {
            var installer = await Find(version, cancel, handler, AppImage);
            // Gardé ouvert du contrôle au renommage : personne ne peut remplacer le fichier entre les deux.
            await using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Delete); // Delete : sans lui, Windows refuse de renommer un fichier ouvert
            await Download(installer, file, percent, cancel, handler);
            file.Position = 0;
            await Check(installer, file, cancel);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101); // rwxr-xr-x
            ready();
            File.Move(path, appImage, overwrite: true);
            Log.Info($"Mise à jour : {Current} vers {version}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new UpdateException(Strings.UpdateNotWritten, e); }
        finally { try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>Fin du nom de l'AppImage publiée, après « CROW-numéro ».</summary>
    internal const string AppImage = "-x86_64.AppImage";

    /// <summary>Relu chez GitHub au moment d'installer.</summary>
    /// <param name="ending">Fin du nom du fichier publié, après « CROW-numéro ».</param>
    internal static async Task<Installer> Find(string version, CancellationToken cancel, HttpMessageHandler? handler = null, string ending = ".exe")
    {
        if (!IsVersion(version)) throw new UpdateException(Strings.UpdateNoInstaller);
        using var client = Client(handler);
        return await Network(async () => InstallerOf(await client.GetStringAsync($"{Api}/tags/v{version}", cancel), version, ending), cancel) ?? throw new UpdateException(Strings.UpdateNoInstaller);
    }

    /// <summary>S'arrête à la taille annoncée. L'empreinte reste à contrôler sur le fichier écrit.</summary>
    internal static async Task Download(Installer installer, Stream target, Action<int> percent, CancellationToken cancel, HttpMessageHandler? handler = null)
    {
        using var client = Client(handler);
        using var response = await Network(() => client.GetAsync(installer.Address, HttpCompletionOption.ResponseHeadersRead, cancel), cancel);
        await using var source = await Network(async () => await response.EnsureSuccessStatusCode().Content.ReadAsStreamAsync(cancel), cancel);
        var buffer = new byte[1 << 17];
        var (done, shown) = (0L, -1);
        while (true)
        {
            using var silent = CancellationTokenSource.CreateLinkedTokenSource(cancel); // une connexion lente continue, une connexion morte s'arrête
            silent.CancelAfter(TimeSpan.FromSeconds(60));
            int read = await Network(async () => await source.ReadAsync(buffer, silent.Token), cancel);
            if (read == 0) break;
            if ((done += read) > installer.Size) break;
            await target.WriteAsync(buffer.AsMemory(0, read), cancel);
            if ((int)(done * 100 / installer.Size) is var now && now != shown) percent(shown = now);
        }
        if (done != installer.Size) throw new UpdateException(Strings.UpdateDamaged);
    }

    internal static async Task Check(Installer installer, Stream file, CancellationToken cancel)
    {
        if (!(await SHA256.HashDataAsync(file, cancel)).AsSpan().SequenceEqual(Convert.FromHexString(installer.Sha256))) throw new UpdateException(Strings.UpdateDamaged);
    }

    static HttpClient Client(HttpMessageHandler? handler)
    {
        var client = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxAnswer };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CROW"); // exigé par GitHub ; la version installée n'est pas envoyée
        return client;
    }

    static async Task<T> Network<T>(Func<Task<T>> read, CancellationToken cancel)
    {
        try { return await read(); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            cancel.ThrowIfCancellationRequested();
            // Les phrases de .NET sont en anglais : le code suffit pour comprendre ou signaler le problème.
            string cause = e is HttpRequestException web ? web.StatusCode is { } code ? $"HTTP {(int)code}" : web.HttpRequestError.ToString() : e.GetType().Name;
            throw new UpdateException(string.Format(Strings.UpdateUnread, cause), e);
        }
    }

    static bool IsPublished(JsonElement release) => !release.GetProperty("draft").GetBoolean() && !release.GetProperty("prerelease").GetBoolean();

    internal static string? Newer(string json, string current)
    {
        using var release = JsonDocument.Parse(json);
        string tag = release.RootElement.GetProperty("tag_name").GetString() ?? "";
        return IsPublished(release.RootElement) && tag.StartsWith('v') && IsNewer(tag[1..], current) ? tag[1..] : null;
    }

    internal static Installer? InstallerOf(string json, string version, string ending = ".exe")
    {
        using var release = JsonDocument.Parse(json);
        var (tag, file) = ($"v{version}", $"CROW-{version}{ending}");
        if (!IsVersion(version) || release.RootElement.GetProperty("tag_name").GetString() != tag || !IsPublished(release.RootElement)) return null;
        foreach (var asset in release.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != file) continue;
            var (size, digest) = (asset.GetProperty("size").GetInt64(), asset.GetProperty("digest").GetString() ?? "");
            // L'adresse est construite ici, jamais reprise de la réponse.
            return size is > 0 and <= MaxInstaller && Digest().IsMatch(digest) ? new($"{Page}/download/{tag}/{file}", size, digest[7..]) : null;
        }
        return null;
    }

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z")]
    private static partial Regex Digest();

    [GeneratedRegex(@"\A[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}\z")]
    private static partial Regex Number();
}
