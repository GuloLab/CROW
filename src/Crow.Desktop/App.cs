using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Crow.Capture;
using Crow.Library;
using Crow.Overlay;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
using Image = System.Windows.Media.Imaging.BitmapSource;

namespace Crow;

/// <summary>CROW sur macOS et Linux. Les noms sont ceux de l'application Windows : les fichiers communs aux deux les appellent.</summary>
sealed class App : Application
{
    // Sous Windows, ce programme ne sert qu'à la mise au point : il ne touche pas aux captures ni aux réglages du vrai CROW.
    static readonly string Place = OperatingSystem.IsWindows() ? "CROW Desktop" : "CROW";

    /// <summary>Dossier des réglages et des captures ; les essais en donnent un autre.</summary>
    internal static string Folder { get; set { (field, index) = (value, null); } } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Place);
    internal static string LibraryFolder => Path.Combine(Folder, "Library");
    internal static string VideoFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify), Place);
    internal static string TempFolder => Path.Combine(Folder, "temp");
    static string SettingsPath => Path.Combine(Folder, "settings.json");

    static CaptureIndex? index;
    internal static CaptureIndex Index => index ??= new(LibraryFolder, Path.Combine(Folder, "index.json"));
    internal static Settings Settings { get; set; } = new();

    static readonly List<Window> windows = [];
    internal static IReadOnlyList<Window> Windows => windows;
    static HomeWindow? home;

    public override void Initialize() { Name = Strings.AppName; Ui.Dress(this); }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Log.Start(Path.Combine(Folder, "logs"));
            Settings = Settings.Load(SettingsPath).Settings;
            try { Directory.Delete(TempFolder, recursive: true); } // images glissées la dernière fois
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var lost = RecentCaptures.Interrupted(LibraryFolder);
            ShowMain();
            string[] files = [.. (desktop.Args ?? []).Where(File.Exists).Select(Path.GetFullPath)];
            if (files.Length > 0) foreach (string file in files) OpenFile(file, home!);
            else if (lost.Count > 0) home!.Opened += async (_, _) => { if (await Ui.Ask(home, Strings.AppName, lost.Count == 1 ? Strings.RecoverOne : string.Format(Strings.RecoverMany, lost.Count))) foreach (string path in lost) OpenProject(path, home); };
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Retient une fenêtre tant qu'elle est ouverte, et la montre.</summary>
    static void Show(Window window)
    {
        windows.Add(window);
        window.Closed += (_, _) => windows.Remove(window);
        window.Show();
    }

    internal static void ShowMain()
    {
        if (home is null) { Show(home = new()); home.Closed += (_, _) => home = null; }
        else home.Activate();
    }

    internal static bool Update(Settings settings)
    {
        Settings = settings;
        try { settings.Save(SettingsPath); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Réglages non enregistrés", e); return false; }
    }

    /// <summary>Relève en arrière-plan les étiquettes des captures nouvelles ou modifiées. Leur texte attend un lecteur (lot 6).</summary>
    internal static async void ReadCaptures()
    {
        var index = Index;
        try { await Task.Run(() => index.Refresh(withText: false)); }
        catch (Exception e) { Log.Error("Lecture des captures", e); }
    }

    /// <summary>Fige le bureau ; null où la capture n'existe pas encore. Les essais donnent un bureau fabriqué.</summary>
    internal static Func<Task<Desk>>? Freeze { get; set; } = OperatingSystem.IsLinux() ? Linux : null;
    static bool capturing;

    static Task<Desk> Linux() => Portal.Needed ? Task.Run(async () => { var image = await Portal.Shoot(); using var x = new X11(); return x.Around(image); })
        : Task.Run(() => { using var x = new X11(); return x.Freeze() with { MoveMouse = MoveMouse }; });
    static void MoveMouse(int x, int y) { using var screen = new X11(); screen.MoveMouse(x, y); }

    /// <summary>Les fenêtres de CROW quittent l'écran, puis la zone se choisit. L'image s'ouvre dans l'éditeur qui l'a demandée, sinon dans un nouveau.</summary>
    internal static async void Capture(Window from, CaptureRequest request, int delay = 0)
    {
        if (capturing || Freeze is null) return;
        capturing = true;
        (Window Window, PixelPoint Place)[] hidden = [.. windows.Where(w => w.IsVisible).Select(w => (w, w.Position))];
        foreach (var (window, _) in hidden) window.Hide();
        (Image Image, Pointer? Pointer)? shot = null;
        bool failed = false;
        try
        {
            do
            {
                if (delay > 0 && !await Countdown.Run(delay)) break;
                await Task.Delay(250); // ponytail: durée fixe, celle des fondus de GNOME et de KDE ; aucun signal ne dit que l'écran est redessiné
                var desk = await Freeze();
                (var zone, bool pointer, delay) = await Selector.Choose(desk, request);
                if (zone is { } z) shot = (desk.Crop(z), pointer ? desk.PointerIn(z) : null);
            } while (delay > 0);
        }
        catch (OperationCanceledException) { } // refusée au bureau par l'utilisateur
        catch (Exception e) { Log.Error("Capture", e); failed = true; }
        foreach (var (window, place) in hidden) { window.Show(); window.Position = place; }
        from.Activate();
        capturing = false;
        if (failed) { await Ui.Ask(from, Strings.CaptureFailedTitle, Strings.CaptureRefused, question: false); return; }
        if (shot is not var (image, drawn)) return;
        var document = CrowDocument.Of(image, DateTime.Now, drawn);
        var (project, path) = (new Project(document, image, null), RecentCaptures.NewPath(LibraryFolder, document.Captured));
        if (from is EditorWindow { IsGone: false } editor) editor.TryReplace(project, path); // la même fenêtre sert à la suite
        else Show(from = new EditorWindow(project, path));
        if (Settings.CopyAfterCapture && !await Copy(from, DocumentRenderer.Final(document, image))) await Ui.Ask(from, Strings.CaptureFailedTitle, Strings.ClipboardBusyText, question: false);
    }

    internal static EditorWindow? EditorOf(string path) => windows.OfType<EditorWindow>().FirstOrDefault(w => !w.IsGone && w.ProjectPath == path);

    /// <summary>Faux si cette capture est ouverte et que ses dernières annotations, masques compris, n'ont pas pu être enregistrées : rien ne doit sortir de son fichier.</summary>
    internal static bool UpToDate(string path) => EditorOf(path)?.Rescue() ?? true;

    /// <summary>Document d'une capture, tel qu'il est dans l'éditeur s'il y est ouvert.</summary>
    internal static async Task<CrowDocument> Document(string path) => EditorOf(path)?.Document ?? await Task.Run(() => CrowFile.Document(path));

    /// <summary>Change ce qui accompagne une capture, ouverte ou non.</summary>
    internal static async Task Note(string path, Func<CrowDocument, CrowDocument> change)
    {
        if (EditorOf(path) is { } editor) { editor.Note(change); return; }
        await Task.Run(() =>
        {
            var project = CrowFile.Read(path);
            if (change(project.Document) is var next && next != project.Document) CrowFile.Write(path, next, project.Image, project.Png!);
        });
    }

    /// <summary>Raison à donner à l'utilisateur quand <see cref="CrowFile.Read(string)"/> échoue.</summary>
    internal static string? WhyUnreadable(Exception e) => e switch
    {
        NotSupportedException => Strings.OpenNewer,
        InvalidDataException => Strings.OpenDamaged,
        IOException or UnauthorizedAccessException => Strings.OpenUnreachable,
        _ => null,
    };

    /// <param name="into">Éditeur où la montrer, à la place de la sienne. Une autre fenêtre : dans un nouvel éditeur.</param>
    internal static async void OpenProject(string path, Window into)
    {
        try
        {
            var project = EditorOf(path) is null ? await Task.Run(() => CrowFile.Read(path)) : null;
            if (EditorOf(path) is { } open) open.Activate(); // aussi s'il a été demandé deux fois
            else if (project is not null && into is EditorWindow editor) editor.Replace(project, path);
            else if (project is not null) Show(new EditorWindow(project, path));
        }
        catch (Exception e) when (WhyUnreadable(e) is { } problem)
        {
            Log.Error("Projet non ouvert", e);
            await Ui.Ask(into, Strings.OpenFailedTitle, $"{problem}\n\n{Path.GetFileName(path)}", question: false);
        }
        if (into is EditorWindow { IsGone: true }) into.Close(); // rien n'a remplacé la capture supprimée
    }

    /// <summary>Une capture de CROW, ou une image dont elle fait une nouvelle capture.</summary>
    internal static async void OpenFile(string path, Window from)
    {
        if (path.EndsWith(RecentCaptures.Extension, StringComparison.OrdinalIgnoreCase)) { OpenProject(path, from is EditorWindow ? from : home ?? from); return; }
        try { New(await Task.Run(() => PictureImport.Open(path, PictureImport.Whole))); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Log.Error("Image non ouverte", e); await Ui.Ask(from, Strings.OpenFailedTitle, Strings.PictureFailed, question: false); }
    }

    internal static void New(Image image)
    {
        var project = new Project(CrowDocument.Of(image, DateTime.Now), image, null);
        Show(new EditorWindow(project, RecentCaptures.NewPath(LibraryFolder, project.Document.Captured)));
    }

    internal static async Task PickFile(Window from)
    {
        var found = await from.StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true, FileTypeFilter = [new(Strings.OpenFileFilter) { Patterns = [.. PictureImport.Extensions.Append(RecentCaptures.Extension).Select(x => "*" + x)] }] });
        foreach (var file in found) if (file.TryGetLocalPath() is { } path) OpenFile(path, from);
    }

    /// <summary>Met un fichier à la Corbeille. Ouvert, un projet laisse sa place au suivant. Faux s'il est toujours là.</summary>
    internal static bool Recycle(string path)
    {
        var open = EditorOf(path);
        open?.Rescue(); // attend une écriture en cours, qui recréerait le fichier
        try { Trash.Take(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { Log.Error("Suppression d'une capture", e); }
        if (File.Exists(path)) return false;
        ReadCaptures(); // son texte sort de l'index
        open?.Vanish();
        return true;
    }

    /// <summary>Montre le fichier dans son dossier ; sous Linux, le dossier seul, faute de commande commune à tous les bureaux.</summary>
    internal static void Reveal(string path)
    {
        try { (OperatingSystem.IsMacOS() ? System.Diagnostics.Process.Start("/usr/bin/open", ["-R", path]) : OperatingSystem.IsLinux() ? System.Diagnostics.Process.Start("xdg-open", [Path.GetDirectoryName(path)!]) : null)?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { Log.Error("Dossier non ouvert", e); }
    }

    /// <summary>Copie une image. Faux si le presse-papiers est indisponible.</summary>
    internal static async Task<bool> Copy(Window from, Image image)
    {
        try { var bitmap = Ui.Bitmap(image); /* sans la libérer : Linux ne la demande qu'au collage */ await from.Clipboard!.SetBitmapAsync(bitmap); await from.Clipboard!.FlushAsync(); return true; }
        catch (Exception e) { Log.Error("Presse-papiers", e); return false; }
    }

    /// <summary>Image à glisser vers une autre application, comme fichier.</summary>
    internal static async Task Drag(Avalonia.Input.PointerPressedEventArgs press, Window from, Image image, DateTime captured)
    {
        string path = Path.Combine(TempFolder, ImageExporter.FileName(captured) + ".png");
        await Task.Run(() => { Directory.CreateDirectory(TempFolder); ImageExporter.Write(path, ImageExporter.Png(image)); });
        if (await from.StorageProvider.TryGetFileFromPathAsync(path) is not { } file) return;
        var data = new Avalonia.Input.DataTransfer();
        data.Add(Avalonia.Input.DataTransferItem.CreateFile(file));
        await Avalonia.Input.DragDrop.DoDragDropAsync(press, data, Avalonia.Input.DragDropEffects.Copy);
    }
}

static class Program
{
    [STAThread]
    static int Main(string[] args) => Build().StartWithClassicDesktopLifetime(args, ShutdownMode.OnLastWindowClose);

    static AppBuilder Build() => AppBuilder.Configure<App>().UsePlatformDetect();
}
