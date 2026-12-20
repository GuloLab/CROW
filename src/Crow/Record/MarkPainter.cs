using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Overlay;
#if WINDOWS
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Picture = Vortice.Direct3D11.ID3D11ShaderResourceView;
#else
using Picture = SkiaSharp.SKImage;
#endif

namespace Crow.Record;

/// <summary>Images des clics, du halo et des raccourcis, à poser sur celle de la vidéo.</summary>
/// <param name="scale">Échelle de l'écran filmé, multipliée par la réduction de la vidéo : les marques suivent la taille du pointeur.</param>
sealed unsafe class MarkPainter : IDisposable
{
    const double Radius = 28, Widest = 1.6; // rayon du disque, et sa taille en disparaissant
    readonly Func<uint[], int, int, Picture> keep;
    readonly int width, height;
    readonly double radius, font;
    readonly Picture halo, disc, ring;
    (string Text, Picture Image, int Width, int Height)? label;

    /// <param name="keep">Garde une image là où la vidéo se dessine : pixels aux couleurs prémultipliées, largeur, hauteur.</param>
    public MarkPainter(Func<uint[], int, int, Picture> keep, int width, int height, double scale)
    {
        (this.keep, this.width, this.height, radius, font) = (keep, width, height, Radius * scale, Math.Max(18 * scale, height * 0.026));
        double side = Math.Ceiling(2 * radius * Widest), r = side / 2 - 2; // dessinés à leur plus grande taille
        halo = Image((int)side, (int)side, d => d.DrawEllipse(Fill(Mark.AmberColor, 0.35), null, new(side / 2, side / 2), r, r));
        // Bords sombre et clair : la marque se voit sur toute couleur.
        disc = Image((int)side, (int)side, d => { d.DrawEllipse(Fill(Mark.AmberColor, 0.6), new(Fill(Mark.InkColor, 0.9), r * 0.14), new(side / 2, side / 2), r * 0.95, r * 0.95); });
        ring = Image((int)side, (int)side, d => { d.DrawEllipse(null, new(Fill(Mark.InkColor, 0.9), r * 0.34), new(side / 2, side / 2), r * 0.83, r * 0.83); d.DrawEllipse(null, new(Fill(Mark.AmberColor, 1), r * 0.2), new(side / 2, side / 2), r * 0.83, r * 0.83); });
        Label("Ctrl"); // prépare la police : le premier texte prend quelques dizaines de millisecondes
    }

    static SolidColorBrush Fill(System.Windows.Media.Color color, double opacity) => new(color) { Opacity = opacity };

    /// <param name="pointer">Pour le halo, dans l'image filmée ; null sans pointeur.</param>
    /// <param name="whole">Place dans la vidéo de ce qui est filmé, à l'échelle <paramref name="scale"/>.</param>
    public IEnumerable<(Picture Image, Viewport Place, float Opacity)> Draw(InputMarks marks, TimeSpan at, (double X, double Y)? pointer, Viewport whole, double scale)
    {
        Viewport Around(double x, double y, double size)
        {
            float r = (float)(radius * size);
            return new((float)(whole.X + x * scale) - r, (float)(whole.Y + y * scale) - r, 2 * r, 2 * r);
        }
        var clicks = marks.Clicks(at).ToList();
        if (marks.ShowsClicks && pointer is var (px, py) && !clicks.Exists(c => c is { Main: true, Size: 1 })) yield return (halo, Around(px, py, 1), 1);
        foreach (var c in clicks) yield return (c.Main ? disc : ring, Around(c.X, c.Y, c.Size), (float)c.Opacity);
        if (marks.Keys(at) is not var (text, opacity)) yield break;
        var (image, w, h) = Label(text);
        float fit = Math.Min(1, (width - 16f) / w), bottom = (float)(font * 1.4);
        yield return (image, new(MathF.Round((width - w * fit) / 2), MathF.Round(Math.Max(0, height - bottom - h * fit)), w * fit, h * fit), (float)opacity);
    }

    (Picture Image, int Width, int Height) Label(string text)
    {
        if (label is { } kept && kept.Text == text) return (kept.Image, kept.Width, kept.Height);
        label?.Image.Dispose();
        var written = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new(new("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), font, Fill(Mark.PlumeColor, 1), 1);
        int w = (int)Math.Ceiling(written.Width + font * 1.4), h = (int)Math.Ceiling(written.Height + font * 0.7);
        var image = Image(w, h, d =>
        {
            d.DrawRoundedRectangle(Fill(Mark.InkColor, 0.9), new(Fill(Mark.PlumeColor, 0.35), 1), new(0.5, 0.5, w - 1, h - 1), font * 0.35, font * 0.35);
            d.DrawText(written, new((w - written.Width) / 2, (h - written.Height) / 2));
        });
        label = (text, image, w, h);
        return (image, w, h);
    }

    Picture Image(int w, int h, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen()) draw(d);
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new uint[w * h];
        bitmap.CopyPixels(pixels, w * 4, 0);
        return keep(pixels, w, h);
    }

#if WINDOWS
    public MarkPainter(ID3D11Device device, int width, int height, double scale) : this((pixels, w, h) =>
    {
        fixed (uint* p = pixels)
        {
            using var texture = device.CreateTexture2D(new Texture2DDescription { Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new(1, 0), BindFlags = BindFlags.ShaderResource }, [new SubresourceData((nint)p, (uint)w * 4)]);
            return device.CreateShaderResourceView(texture);
        }
    }, width, height, scale) { }
#endif

    public void Dispose() { halo.Dispose(); disc.Dispose(); ring.Dispose(); label?.Image.Dispose(); }
}
