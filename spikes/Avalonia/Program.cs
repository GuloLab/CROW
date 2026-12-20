using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Crow.Capture;
using Crow.Overlay;
using PixelRect = Crow.Capture.PixelRect;

// Selecteur <dossier> : trace une zone par des événements simulés à l'intérieur du programme, sans fenêtre, ni souris, ni clavier réels.
Console.OutputEncoding = System.Text.Encoding.UTF8;
string folder = args[0];
Directory.CreateDirectory(folder);
AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
Console.WriteLine($"Avalonia {typeof(Window).Assembly.GetName().Version}, SkiaSharp {typeof(SkiaSharp.SKCanvas).Assembly.GetName().Version}");
foreach (double scale in new[] { 1, 1.5, 2 })
{
    var screen = new PixelRect(0, 0, 1920, 1080);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var window = new Selector(Page(screen.Width, screen.Height), screen, scale);
    window.SetRenderScaling(scale);
    window.Show();
    Point At(int x, int y) => new((x + 0.5) / scale, (y + 0.5) / scale);
    window.MouseMove(At(500, 300));
    Dispatcher.UIThread.RunJobs();
    window.CaptureRenderedFrame()!.Save(Path.Combine(folder, $"vise-{scale * 100}.png"), PngBitmapEncoderOptions.Default);
    long first = watch.ElapsedMilliseconds;
    window.MouseDown(At(500, 300), MouseButton.Left);
    window.MouseMove(At(900, 500));
    window.MouseMove(At(1299, 799));
    watch.Restart();
    Dispatcher.UIThread.RunJobs();
    using var frame = window.CaptureRenderedFrame()!;
    long next = watch.ElapsedMilliseconds;
    frame.Save(Path.Combine(folder, $"trace-{scale * 100}.png"), PngBitmapEncoderOptions.Default);
    window.MouseUp(At(1299, 799), MouseButton.Left);
    var expected = new PixelRect(500, 300, 800, 500);
    bool good = window.Result == expected && (frame.PixelSize.Width, frame.PixelSize.Height) == (screen.Width, screen.Height);
    Console.WriteLine($"{scale * 100} % : image {frame.PixelSize}, zone {window.Result}, première image {first} ms, suivante {next} ms : {(good ? "RÉUSSI" : "ÉCHEC")}");
    if (!good) Environment.ExitCode = 1;
    window.Close();
}

static WriteableBitmap Page(int width, int height)
{
    var p = new int[width * height];
    for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            p[y * width + x] = y < 60 ? unchecked((int)0xFF2B3A55) : y % 40 is > 14 and < 24 && x % 480 is > 40 and < 400 && (x / 5 + y / 40) % 4 != 0 ? unchecked((int)0xFF3A4250) : (x + y) % 2 == 0 && x > 1500 && y > 800 ? unchecked((int)0xFF1E73E8) : unchecked((int)0xFFF4F6FA);
    var image = new WriteableBitmap(new(width, height), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
    using var to = image.Lock();
    for (int y = 0; y < height; y++) System.Runtime.InteropServices.Marshal.Copy(p, y * width, to.Address + y * to.RowBytes, width);
    return image;
}

sealed class App : Application { public override void Initialize() => Styles.Add(new FluentTheme()); }

sealed class Selector : Window
{
    readonly SelectionCursor cursor;
    readonly Surface surface;
    readonly double scale;
    public PixelRect? Result { get; private set; }

    public Selector(WriteableBitmap image, PixelRect screen, double scale)
    {
        this.scale = scale;
        cursor = new([screen], (0, 0), _ => screen);
        (WindowDecorations, Topmost, ShowInTaskbar, Width, Height) = (WindowDecorations.None, true, false, screen.Width / scale, screen.Height / scale);
        Content = surface = new(image, cursor, scale);
    }

    (int, int) Pixel(PointerEventArgs e) => e.GetPosition(this) is var p ? ((int)(p.X * scale), (int)(p.Y * scale)) : default;
    protected override void OnPointerMoved(PointerEventArgs e) { cursor.To(Pixel(e)); surface.InvalidateVisual(); }
    protected override void OnPointerPressed(PointerPressedEventArgs e) { e.Pointer.Capture(this); cursor.Press(Pixel(e)); surface.InvalidateVisual(); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { if (cursor.Release(Pixel(e), adjust: false)) Result = cursor.Selection; }
}

/// <summary>Image figée, voile, cadre, lignes de repère, loupe et taille : le dessin de SelectionMarks et de Magnifier, en pixels physiques.</summary>
sealed class Surface : Control
{
    static readonly IBrush Ink = Solid(0xFF15181E), Plume = Solid(0xFFF6F7F9), Amber = Solid(0xFFFFB000), Edge = Solid(0xFF5A6270), Veil = Solid(0x8C15181E), Grid = Solid(0x2E15181E), Axis = Solid(0x66FFB000);
    static ImmutableSolidColorBrush Solid(uint c) => new(Color.FromUInt32(c));
    readonly WriteableBitmap image;
    readonly SelectionCursor cursor;
    readonly double scale;

    public Surface(WriteableBitmap image, SelectionCursor cursor, double scale)
    {
        (this.image, this.cursor, this.scale) = (image, cursor, scale);
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    public override void Render(DrawingContext dc)
    {
        using var pixels = dc.PushTransform(Matrix.CreateScale(1 / scale, 1 / scale)); // ensuite, une unité vaut un pixel de l'écran
        var size = image.PixelSize;
        var all = new Rect(0, 0, size.Width, size.Height);
        var (at, drawn) = (cursor.At, cursor.Selection);
        var zone = new Rect(drawn.X, drawn.Y, drawn.Width, drawn.Height);
        dc.DrawImage(image, all, all);
        dc.DrawRectangle(Veil, null, all);
        dc.DrawImage(image, zone, zone);
        double t = Math.Round(scale);
        if (cursor.Drawing) DrawFrame(dc, zone, t);
        else
            foreach (var (brush, wide) in new[] { (Ink, 3 * t), (Amber, t) })
                foreach (double start in new[] { -size.Width, 16 * t })
                {
                    dc.DrawRectangle(brush, null, new(at.X + start, at.Y + (t - wide) / 2, size.Width - 16 * t, wide));
                    dc.DrawRectangle(brush, null, new(at.X + (t - wide) / 2, at.Y + start, wide, size.Width - 16 * t));
                }
        var text = Text($"{drawn.Width} × {drawn.Height}", 13 * scale);
        var box = new Rect(zone.X, Math.Max(8 * t, zone.Y - 8 * t - text.Height - 5 * t), text.Width + 16 * t, text.Height + 5 * t);
        dc.DrawRectangle(Ink, new Pen(Edge, t), box, 4 * t, 4 * t);
        dc.DrawText(text, new(box.X + 8 * t, box.Y + 2 * t));
        DrawMagnifier(dc, at, t, size);
    }

    static FormattedText Text(string text, double size) => new(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, Plume);

    static void DrawFrame(DrawingContext dc, Rect z, double t)
    {
        dc.DrawRectangle(null, new Pen(Ink, 2 * t), z.Inflate(t));
        dc.DrawRectangle(null, new Pen(Plume, t, new DashStyle([4, 4], 0), PenLineCap.Flat), z.Inflate(t / 2));
        double length = 20 * t, midX = Math.Round(z.Center.X - length / 2), midY = Math.Round(z.Center.Y - length / 2);
        foreach (var (brush, thick, edge) in new[] { (Ink, 4 * t, t), (Amber, 3 * t, 0.0) })
        {
            foreach (double y in new[] { z.Y - thick, z.Bottom }) dc.DrawRectangle(brush, null, new(midX - edge, y, length + 2 * edge, thick));
            foreach (double x in new[] { z.X - thick, z.Right }) dc.DrawRectangle(brush, null, new(x, midY - edge, thick, length + 2 * edge));
            foreach (bool right in new[] { false, true })
                foreach (bool bottom in new[] { false, true })
                {
                    dc.DrawRectangle(brush, null, new(right ? z.Right - length - edge : z.X - thick, bottom ? z.Bottom : z.Y - thick, length + thick + edge, thick));
                    dc.DrawRectangle(brush, null, new(right ? z.Right : z.X - thick, bottom ? z.Bottom - length - edge : z.Y - thick, thick, length + thick + edge));
                }
        }
    }

    void DrawMagnifier(DrawingContext dc, (int X, int Y) at, double t, PixelSize screen)
    {
        const int Side = 21;
        double zoom = Math.Round(8 * scale), side = Side * zoom, gap = 24 * scale;
        var text = Text($"{at.X}, {at.Y}", 13 * scale);
        double height = side + text.Height + 9 * t;
        double x = at.X + gap + side <= screen.Width ? at.X + gap : at.X - gap - side, y = at.Y + gap + height <= screen.Height ? at.Y + gap : at.Y - gap - height;
        dc.DrawRectangle(Ink, new Pen(Edge, t), new(x - t, y - t, side + 2 * t, height + 2 * t));
        dc.DrawImage(image, new(at.X - Side / 2, at.Y - Side / 2, Side, Side), new(x, y, side, side));
        double middle = Side / 2 * zoom;
        for (int i = 1; i < Side; i++)
        {
            dc.DrawRectangle(Grid, null, new(x + i * zoom, y, t, side));
            dc.DrawRectangle(Grid, null, new(x, y + i * zoom, side, t));
        }
        foreach (double start in new[] { 0, middle + zoom })
        {
            dc.DrawRectangle(Axis, null, new(x + start, y + middle, middle, zoom));
            dc.DrawRectangle(Axis, null, new(x + middle, y + start, zoom, middle));
        }
        dc.DrawRectangle(null, new Pen(Amber, t), new Rect(x + middle, y + middle, zoom, zoom).Inflate(t));
        dc.DrawText(text, new(x + (side - text.Width) / 2, y + side + 4 * t));
    }
}
