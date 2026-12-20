using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Crow.Capture;
using Crow.Library;
using Crow.Write;
using Pixels = System.Windows.Media.Imaging.BitmapSource;

namespace Crow.Tests;

/// <summary>Le bureau simulé des essais, dont les captures vivent dans un dossier provisoire.</summary>
static class Screen
{
    static readonly Lazy<HeadlessUnitTestSession> session = new(() => HeadlessUnitTestSession.StartNew(typeof(Screen))); // pas dès Isolate : son fil attendrait la fin du chargement, qui l'attend
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().UseHeadless(new() { UseHeadlessDrawing = false });

    /// <summary>Avant tout essai : aucun ne doit pouvoir toucher aux vraies captures ni aux vrais réglages.</summary>
    [ModuleInitializer]
    internal static void Isolate() => NewFolder();
    static void NewFolder() { App.Folder = Directory.CreateTempSubdirectory("crow-desktop").FullName; App.VideoFolder = Path.Combine(App.Folder, "videos"); App.Settings = new(); App.Freeze = () => Task.FromResult(Desk()); Directory.CreateDirectory(App.LibraryFolder); Fake(); }

    /// <summary>Ce que CROW a demandé au bureau, au lieu du vrai.</summary>
    public static readonly List<string> Asked = [];
    static void Fake()
    {
        Asked.Clear();
        var desk = Desk();
        App.Layout = () => (desk.Screens, desk.Screens[0], true);
        App.Pass = (window, on) => Asked.Add($"traverser {on}");
        App.Active = () => 42;
        App.Activate = window => Asked.Add($"clavier {window}");
        App.Notify = (title, _, _) => Asked.Add(title);
        App.Hotkeys = new(_ => { }, h => h.Key != System.Windows.Input.Key.F12, h => Asked.Add($"rendre {h}")); // F12 : prise par une autre application
    }

    static readonly SemaphoreSlim alone = new(1);
    public static async Task Run(Func<Task> test)
    {
        await alone.WaitAsync(); // un seul App, pour tous les essais
        try
        {
            NewFolder();
            string folder = App.Folder;
            await session.Value.Dispatch(async () => { await test(); return 0; }, default);
            try { Directory.Delete(folder, true); } catch (IOException) { } // une lecture s'achève encore
        }
        finally { alone.Release(); }
    }

    /// <summary>Image unie et opaque, avec un carré bleu de 10 pixels en (20, 20).</summary>
    public static Pixels Page(int width = 400, int height = 300, uint color = 0xFFF4F6FA)
    {
        var p = new uint[width * height];
        for (int i = 0; i < p.Length; i++) p[i] = i % width is >= 20 and < 30 && i / width is >= 20 and < 30 ? 0xFF1E73E8 : color;
        return Pixels.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, p, width * 4);
    }

    /// <summary>Deux écrans côte à côte, de couleurs différentes ; deux fenêtres qui se chevauchent sur le premier, et un pointeur rouge de 10 pixels en (500, 400).</summary>
    public static Desk Desk()
    {
        const int Width = 2400, Height = 800;
        var p = new uint[Width * Height];
        for (int i = 0; i < p.Length; i++) p[i] = (i % Width, i / Width) switch { ( >= 300 and < 700, >= 200 and < 500) => 0xFFF4F6FA, ( >= 600 and < 1000, >= 300 and < 700) => 0xFF2E9E44, ( < 1400, _) => 0xFF3A5A8C, _ => 0xFF8C5A3A };
        var arrow = new uint[100];
        Array.Fill(arrow, 0xFFE03030);
        return new(Pixels.Create(Width, Height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, p, Width * 4), new(0, 0, Width, Height), [new(0, 0, 1400, 800), new(1400, 0, 1000, 800)], [new(300, 200, 400, 300), new(600, 300, 400, 400)],
            (new(500, 400, 10, 10), Pixels.Create(10, 10, 96, 96, System.Windows.Media.PixelFormats.Pbgra32, null, arrow, 40)), (500, 400));
    }

    public static string Saved(string name, Pixels image, Func<CrowDocument, CrowDocument>? change = null)
    {
        string path = Path.Combine(App.LibraryFolder, name + ".crow");
        var document = CrowDocument.Of(image, new(2026, 12, 20, 10, 0, 0));
        CrowFile.Write(path, change?.Invoke(document) ?? document, image, ImageExporter.Png(image));
        return path;
    }

    public static EditorWindow Open(string path, double width = 1500, double height = 900)
    {
        var window = new EditorWindow(CrowFile.Read(path), path);
        window.Show();
        (window.Width, window.Height) = (width, height);
        Jobs();
        window.Canvas.SetZoom(1, new(window.Canvas.Bounds.Width / 2, window.Canvas.Bounds.Height / 2));
        Jobs();
        return window;
    }

    public static void Jobs() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }

    /// <summary>Attend un travail fait hors du fil de l'interface.</summary>
    public static async Task Until(Func<bool> done, string what, int tries = 250)
    {
        for (int i = 0; i < tries; i++) { Jobs(); if (done()) return; await Task.Delay(20); }
        throw new TimeoutException(what);
    }

    /// <summary>Point de l'image, dans la fenêtre.</summary>
    public static Point On(this EditorWindow w, double x, double y) { var p = w.Canvas.FromImage(new(x, y)); return w.Canvas.TranslatePoint(new(p.X, p.Y), w)!.Value; }
    public static void Drag(this EditorWindow w, double x, double y, double toX, double toY, RawInputModifiers keys = default)
    {
        w.MouseMove(w.On(x, y), keys);
        w.MouseDown(w.On(x, y), MouseButton.Left, keys);
        w.MouseMove(w.On((x + toX) / 2, (y + toY) / 2), keys | RawInputModifiers.LeftMouseButton);
        w.MouseMove(w.On(toX, toY), keys | RawInputModifiers.LeftMouseButton);
        w.MouseUp(w.On(toX, toY), MouseButton.Left, keys);
        Jobs();
    }
    public static void Click(this Window w, Point at, int count = 1) { w.MouseMove(at); for (; count > 0; count--) { w.MouseDown(at, MouseButton.Left); w.MouseUp(at, MouseButton.Left); } Jobs(); }
    public static void Click(this Window w, Control control) => w.Click(control.TranslatePoint(new(control.Bounds.Width / 2, control.Bounds.Height / 2), w)!.Value);
    public static void Press(this Window w, Key key, RawInputModifiers keys = default) { w.KeyPress(key, keys, PhysicalKey.None, null); if (w.IsVisible) w.KeyRelease(key, keys, PhysicalKey.None, null); Jobs(); }
    public static IEnumerable<T> All<T>(this Visual of) where T : Visual => of.GetVisualDescendants().OfType<T>();

    /// <summary>Couleur affichée, 0xAARRGGBB.</summary>
    public static uint Seen(this Window w, Point at)
    {
        Jobs();
        using var frame = w.CaptureRenderedFrame()!;
        return At(frame, (int)(at.X * w.RenderScaling), (int)(at.Y * w.RenderScaling));
    }
    public static unsafe uint At(Bitmap image, int x, int y)
    {
        uint p;
        image.CopyPixels(new(x, y, 1, 1), (nint)(&p), 4, 4);
        return image.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? (p & 0xFF00FF00) | (p & 0xFF) << 16 | (p >> 16 & 0xFF) : p;
    }

    /// <summary>Garde une image à regarder, si CROW_LOOK donne un dossier.</summary>
    public static void Keep(this Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("CROW_LOOK") is not { Length: > 0 } folder) return;
        Jobs();
        using var frame = w.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}
