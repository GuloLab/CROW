using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Crow.Write;

/// <summary>Flou et pixellisation de l'image d'origine. Effets visuels, parfois réversibles : seul <see cref="Redaction"/> protège un secret.</summary>
static class PixelEffects
{
    // L'image calculée n'est gardée que tant qu'elle est affichée : l'historique retient les annotations, pas leurs pixels.
    sealed record Cached(BitmapSource Source, (Int32Rect Box, uint Color)[] Masks, WeakReference<BitmapSource> Image);
    static readonly ConditionalWeakTable<Effect, Cached> cache = new();

    public static void Draw(DrawingContext dc, Effect effect, CrowDocument document, BitmapSource source)
    {
        var image = new Rect(0, 0, document.Source.Width, document.Source.Height);
        if (Pixels(effect, image) is not { } box) return;
        dc.DrawImage(Image(effect, box, document, source), new(box.X, box.Y, box.Width, box.Height));
    }

    static Int32Rect? Pixels(Span span, Rect within)
    {
        var r = Rect.Intersect(DocumentRenderer.PixelBox(span), within);
        return r.IsEmpty || r.Width < 1 || r.Height < 1 ? null : new((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
    }

    internal static BitmapSource Image(Effect effect, Int32Rect box, CrowDocument document, BitmapSource source)
    {
        // Masques d'abord : sans quoi le flou étalerait autour d'un masque la couleur de ce qu'il cache.
        var masks = document.Items.OfType<Redaction>().Where(m => !m.Hidden)
            .Select(m => (Box: Pixels(m, new(box.X, box.Y, box.Width, box.Height)), DocumentRenderer.Opaque(m.Style.Color)))
            .Where(m => m.Box is not null)
            .Select(m => (m.Box!.Value, 0xFF000000 | (uint)(m.Item2.R << 16 | m.Item2.G << 8 | m.Item2.B))).ToArray();
        if (cache.TryGetValue(effect, out var known) && known.Source == source && known.Masks.SequenceEqual(masks) && known.Image.TryGetTarget(out var done)) return done;

        var pixels = new uint[box.Width * box.Height];
        new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0).CopyPixels(box, pixels, box.Width * 4, 0);
        foreach (var (m, color) in masks)
            for (int y = 0; y < m.Height; y++) pixels.AsSpan((m.Y - box.Y + y) * box.Width + m.X - box.X, m.Width).Fill(color);

        int strength = (int)Math.Clamp(Math.Round(effect.Strength), 1, Math.Max(box.Width, box.Height));
        if (effect.Kind == EffectKind.Pixelate) Pixelate(pixels, box.Width, box.Height, strength);
        else Blur(ref pixels, box.Width, box.Height, Math.Max(1, strength / 2));
        var result = BitmapSource.Create(box.Width, box.Height, 96, 96, PixelFormats.Pbgra32, null, pixels, box.Width * 4);
        result.Freeze();
        cache.AddOrUpdate(effect, new(source, masks, new(result)));
        return result;
    }

    /// <summary>Chaque carreau prend sa couleur moyenne.</summary>
    static void Pixelate(uint[] p, int width, int height, int side) => Parallel.For(0, (height + side - 1) / side, row =>
    {
        int top = row * side, bottom = Math.Min(height, top + side);
        for (int left = 0; left < width; left += side)
        {
            int right = Math.Min(width, left + side);
            long b = 0, g = 0, r = 0, a = 0, n = (long)(bottom - top) * (right - left);
            for (int y = top; y < bottom; y++)
                foreach (uint c in p.AsSpan(y * width + left, right - left)) { b += c & 255; g += c >> 8 & 255; r += c >> 16 & 255; a += c >> 24; }
            uint mean = (uint)((b + n / 2) / n | (g + n / 2) / n << 8 | (r + n / 2) / n << 16 | (a + n / 2) / n << 24);
            for (int y = top; y < bottom; y++) p.AsSpan(y * width + left, right - left).Fill(mean);
        }
    });

    /// <summary>Trois moyennes glissantes dans chaque sens, très proches d'un flou gaussien. Durée indépendante du rayon.</summary>
    static void Blur(ref uint[] p, int width, int height, int radius)
    {
        var other = new uint[p.Length];
        for (int i = 0; i < 2; i++)
        {
            for (int pass = 0; pass < 3; pass++) { Rows(p, other, width, height, radius); (p, other) = (other, p); }
            Turn(p, other, width, height);
            (p, other, width, height) = (other, p, height, width);
        }
    }

    static void Rows(uint[] from, uint[] to, int width, int height, int radius) => Parallel.For(0, height, y =>
    {
        var line = from.AsSpan(y * width, width);
        var result = to.AsSpan(y * width, width);
        uint n = (uint)(2 * radius + 1), b = 0, g = 0, r = 0, a = 0;
        for (int i = -radius; i <= radius; i++) Add(line[Math.Clamp(i, 0, width - 1)]); // au bord, le dernier pixel est répété
        for (int x = 0; x < width; x++)
        {
            result[x] = (b + n / 2) / n | (g + n / 2) / n << 8 | (r + n / 2) / n << 16 | (a + n / 2) / n << 24;
            uint old = line[Math.Max(0, x - radius)];
            b -= old & 255; g -= old >> 8 & 255; r -= old >> 16 & 255; a -= old >> 24;
            Add(line[Math.Min(width - 1, x + radius + 1)]);
        }

        void Add(uint c) { b += c & 255; g += c >> 8 & 255; r += c >> 16 & 255; a += c >> 24; }
    });

    /// <summary>Lignes et colonnes échangées, par blocs pour rester dans le cache du processeur.</summary>
    static void Turn(uint[] from, uint[] to, int width, int height) => Parallel.For(0, (height + 31) / 32, block =>
    {
        int bottom = Math.Min(height, block * 32 + 32);
        for (int left = 0; left < width; left += 32)
            for (int y = block * 32; y < bottom; y++)
                for (int x = left; x < Math.Min(width, left + 32); x++) to[x * height + y] = from[y * width + x];
    });
}
