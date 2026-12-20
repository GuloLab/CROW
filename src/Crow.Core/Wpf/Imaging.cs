using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace System.Windows.Media
{
    public readonly record struct PixelFormat(int BitsPerPixel, string Name);

    public static class PixelFormats
    {
        public static PixelFormat Bgra32 { get; } = new(32, nameof(Bgra32));
        /// <summary>Couleurs déjà multipliées par l'opacité.</summary>
        public static PixelFormat Pbgra32 { get; } = new(32, nameof(Pbgra32));
        /// <summary>Quatrième octet ignoré : toujours opaque.</summary>
        public static PixelFormat Bgr32 { get; } = new(32, nameof(Bgr32));
        public static PixelFormat BlackWhite { get; } = new(1, nameof(BlackWhite));
        public static PixelFormat Indexed1 { get; } = new(1, nameof(Indexed1));
        public static PixelFormat Gray8 { get; } = new(8, nameof(Gray8));
    }
}

namespace System.Windows.Media.Imaging
{
    /// <summary>Pixels d'une image. Jamais modifiés, sauf par <see cref="RenderTargetBitmap"/> avant de servir.</summary>
    public class BitmapSource : Freezable
    {
        readonly Lazy<byte[]> data; // épinglés : Skia les lit sur place
        SKImage? skia;

        public int PixelWidth { get; }
        public int PixelHeight { get; }
        public PixelFormat Format { get; }
        public BitmapPalette? Palette { get; }
        internal int Stride => (PixelWidth * Format.BitsPerPixel + 7) / 8;
        internal virtual byte[] Data => data.Value;

        internal BitmapSource(int width, int height, PixelFormat format, BitmapPalette? palette, Func<byte[]> load) => (PixelWidth, PixelHeight, Format, Palette, data) = (width, height, format, palette, new(load));
        internal BitmapSource(int width, int height, PixelFormat format, BitmapPalette? palette, byte[] pixels) : this(width, height, format, palette, () => pixels) { }

        internal static byte[] Buffer(int size) => GC.AllocateUninitializedArray<byte>(size, pinned: true);

        public static BitmapSource Create(int width, int height, double dpiX, double dpiY, PixelFormat format, BitmapPalette? palette, Array pixels, int stride)
        {
            var from = MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(pixels), System.Buffer.ByteLength(pixels));
            int row = (width * format.BitsPerPixel + 7) / 8;
            var copy = Buffer(row * height);
            for (int y = 0; y < height; y++) from.Slice(y * stride, row).CopyTo(copy.AsSpan(y * row));
            return new(width, height, format, palette, copy);
        }

        public void CopyPixels(Array to, int stride, int offset) => CopyPixels(new(0, 0, PixelWidth, PixelHeight), to, stride, offset);

        /// <param name="offset">En éléments de <paramref name="to"/>.</param>
        public void CopyPixels(Int32Rect part, Array to, int stride, int offset)
        {
            if (part.IsEmpty) part = new(0, 0, PixelWidth, PixelHeight);
            int bits = Format.BitsPerPixel, row = (part.Width * bits + 7) / 8;
            if (part.X * bits % 8 != 0) throw new NotSupportedException("Colonne au milieu d'un octet.");
            if (part.X < 0 || part.Y < 0 || part.X + part.Width > PixelWidth || part.Y + part.Height > PixelHeight) throw new ArgumentOutOfRangeException(nameof(part));
            var target = MemoryMarshal.CreateSpan(ref MemoryMarshal.GetArrayDataReference(to), System.Buffer.ByteLength(to))[(offset * Marshal.SizeOf(to.GetType().GetElementType()!))..];
            for (int y = 0; y < part.Height; y++) Data.AsSpan((part.Y + y) * Stride + part.X * bits / 8, row).CopyTo(target[(y * stride)..]);
        }

        /// <summary>Pour dessiner. Les octets restent ceux d'ici.</summary>
        internal SKImage Skia
        {
            get
            {
                if (skia is { } known) return known;
                var from = Format.BitsPerPixel == 32 ? this : new FormatConvertedBitmap(this, PixelFormats.Bgra32, null, 0);
                var bytes = from.Data;
                var info = new SKImageInfo(PixelWidth, PixelHeight, SKColorType.Bgra8888, from.Format == PixelFormats.Pbgra32 ? SKAlphaType.Premul : from.Format == PixelFormats.Bgr32 ? SKAlphaType.Opaque : SKAlphaType.Unpremul);
                using var map = new SKPixmap(info, Marshal.UnsafeAddrOfPinnedArrayElement(bytes, 0), PixelWidth * 4);
                return skia = SKImage.FromPixels(map, (_, _) => GC.KeepAlive(bytes)); // la fonction retient les octets tant que l'image vit
            }
        }

        /// <summary>L'image a changé : la copie de Skia n'est plus la bonne.</summary>
        protected void Changed() => skia = null;
    }

    /// <summary>Une partie d'une image.</summary>
    public sealed class CroppedBitmap(BitmapSource source, Int32Rect part) : BitmapSource(part.Width, part.Height, source.Format, source.Palette, () =>
    {
        var pixels = Buffer((part.Width * source.Format.BitsPerPixel + 7) / 8 * part.Height);
        source.CopyPixels(part, pixels, (part.Width * source.Format.BitsPerPixel + 7) / 8, 0);
        return pixels;
    });

    public sealed class BitmapPalette(IList<Color> colors) { public IList<Color> Colors { get; } = colors; }

    /// <summary>La même image dans un autre format.</summary>
    public sealed class FormatConvertedBitmap(BitmapSource source, PixelFormat format, BitmapPalette? palette, double alphaThreshold)
        : BitmapSource(source.PixelWidth, source.PixelHeight, format, palette, () => Convert(source, format))
    {
        static byte[] Convert(BitmapSource from, PixelFormat to)
        {
            if (from.Format == to) return from.Data;
            int width = from.PixelWidth, height = from.PixelHeight, stride = (width * to.BitsPerPixel + 7) / 8;
            var result = Buffer(stride * height);
            if (to.BitsPerPixel < 32) Array.Clear(result);
            Parallel.For(0, height, y =>
            {
                var input = from.Data.AsSpan(y * from.Stride, from.Stride);
                var output = result.AsSpan(y * stride, stride);
                for (int x = 0; x < width; x++)
                {
                    uint c = Read(input, x); // opacité séparée
                    if (to == PixelFormats.Bgra32) Put(output, x, c);
                    else if (to == PixelFormats.Bgr32) Put(output, x, c | 0xFF000000);
                    else if (to == PixelFormats.Pbgra32) Put(output, x, Multiplied(c));
                    else
                    {
                        uint gray = ((c >> 16 & 255) * 299 + (c >> 8 & 255) * 587 + (c & 255) * 114 + 500) / 1000;
                        if (to == PixelFormats.Gray8) output[x] = (byte)gray;
                        else if (to == PixelFormats.BlackWhite) { if (gray > 127) output[x / 8] |= (byte)(0x80 >> x % 8); }
                        else throw new NotSupportedException($"Conversion en {to.Name}");
                    }
                }
            });
            return result;

            static void Put(Span<byte> row, int x, uint c) => MemoryMarshal.Cast<byte, uint>(row)[x] = c;

            uint Read(ReadOnlySpan<byte> row, int x)
            {
                if (from.Format.BitsPerPixel == 32)
                {
                    uint c = MemoryMarshal.Cast<byte, uint>(row)[x];
                    return from.Format == PixelFormats.Bgr32 ? c | 0xFF000000 : from.Format == PixelFormats.Pbgra32 ? Divided(c) : c;
                }
                if (from.Format == PixelFormats.Gray8) return 0xFF000000 | row[x] * 0x010101u;
                bool on = (row[x / 8] & 0x80 >> x % 8) != 0;
                if (from.Format == PixelFormats.BlackWhite) return on ? 0xFFFFFFFF : 0xFF000000;
                var color = from.Palette!.Colors[on ? 1 : 0];
                return (uint)(color.A << 24 | color.R << 16 | color.G << 8 | color.B);
            }
        }

        static uint Multiplied(uint c)
        {
            uint a = c >> 24;
            return a == 255 ? c : a << 24 | Scale(c >> 16 & 255, a) << 16 | Scale(c >> 8 & 255, a) << 8 | Scale(c & 255, a);
            static uint Scale(uint v, uint a) => (v * a + 127) / 255;
        }

        static uint Divided(uint c)
        {
            uint a = c >> 24;
            return a == 255 ? c : a == 0 ? 0 : a << 24 | Scale(c >> 16 & 255, a) << 16 | Scale(c >> 8 & 255, a) << 8 | Scale(c & 255, a);
            static uint Scale(uint v, uint a) => Math.Min(255, (v * 255 + a / 2) / a);
        }
    }

    /// <summary>Retournée, tournée d'un quart de tour ou réduite.</summary>
    public sealed class TransformedBitmap : BitmapSource
    {
        public TransformedBitmap(BitmapSource source, Transform transform) : base(Size(source, transform).Width, Size(source, transform).Height, Kind(source), null, () => Pixels(source, transform.Value, Size(source, transform))) { }

        static PixelFormat Kind(BitmapSource source) => source.Format.BitsPerPixel == 32 ? source.Format : PixelFormats.Bgra32;

        static (int Width, int Height) Size(BitmapSource s, Transform t) =>
            t.Value is var m ? (Math.Max(1, (int)Math.Round(Math.Abs(s.PixelWidth * m.M11 + s.PixelHeight * m.M21))), Math.Max(1, (int)Math.Round(Math.Abs(s.PixelWidth * m.M12 + s.PixelHeight * m.M22)))) : default;

        static byte[] Pixels(BitmapSource source, Matrix m, (int Width, int Height) size)
        {
            if (source.Format.BitsPerPixel < 32) source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int width = source.PixelWidth, height = source.PixelHeight;
            var result = Buffer(size.Width * size.Height * 4);
            if (Math.Abs(Math.Abs(m.M11 * m.M22 - m.M12 * m.M21) - 1) < 1e-9) // sans changer de taille : pixel par pixel, exact
            {
                var (xx, xy, yx, yy) = ((int)Math.Round(m.M11), (int)Math.Round(m.M12), (int)Math.Round(m.M21), (int)Math.Round(m.M22));
                int left = Math.Min(0, xx * (width - 1)) + Math.Min(0, yx * (height - 1)), top = Math.Min(0, xy * (width - 1)) + Math.Min(0, yy * (height - 1));
                Parallel.For(0, height, y =>
                {
                    var from = MemoryMarshal.Cast<byte, uint>(source.Data.AsSpan(y * width * 4, width * 4));
                    var to = MemoryMarshal.Cast<byte, uint>(result.AsSpan());
                    for (int x = 0; x < width; x++) to[(x * xy + y * yy - top) * size.Width + x * xx + y * yx - left] = from[x];
                });
                return result;
            }
            var alpha = source.Format == PixelFormats.Pbgra32 ? SKAlphaType.Premul : source.Format == PixelFormats.Bgr32 ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
            using var target = new SKPixmap(new(size.Width, size.Height, SKColorType.Bgra8888, alpha), Marshal.UnsafeAddrOfPinnedArrayElement(result, 0), size.Width * 4);
            using var surface = SKSurface.Create(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.DrawImage(source.Skia, new SKRect(0, 0, size.Width, size.Height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            using var small = surface.Snapshot();
            if (!small.ReadPixels(target, 0, 0)) throw new InvalidOperationException("Image non réduite.");
            return result;
        }
    }

    public enum BitmapCreateOptions { None = 0, PreservePixelFormat = 1, DelayCreation = 2 }
    public enum BitmapCacheOption { Default = 0, OnLoad = 1, None = 2 }

    /// <summary>Calcule les pixels tout de suite, sans retenir l'image de départ.</summary>
    public sealed class CachedBitmap(BitmapSource source, BitmapCreateOptions options, BitmapCacheOption cache) : BitmapSource(source.PixelWidth, source.PixelHeight, source.Format, source.Palette, source.Data);

    public sealed class RenderTargetBitmap(int width, int height, double dpiX, double dpiY, PixelFormat format) : BitmapSource(width, height, format, null, new byte[0])
    {
        readonly byte[] pixels = Clear(Buffer(width * height * 4));
        static byte[] Clear(byte[] all) { Array.Clear(all); return all; }
        internal override byte[] Data => pixels;

        public void Render(DrawingVisual visual)
        {
            using var surface = SKSurface.Create(new SKImageInfo(PixelWidth, PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul), Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0), PixelWidth * 4);
            if (visual.Picture is { } picture) surface.Canvas.DrawPicture(picture);
            surface.Flush();
            Changed();
        }
    }

    /// <summary>Ce qu'un appareil photo note de son orientation.</summary>
    public sealed class BitmapMetadata(SKEncodedOrigin origin) { public object? GetQuery(string name) => name == "System.Photo.Orientation" ? (ushort)origin : null; }

    public sealed class BitmapFrame : BitmapSource
    {
        public object? Metadata { get; }
        internal BitmapFrame(int width, int height, PixelFormat format, Func<byte[]> load, object? metadata) : base(width, height, format, null, load) => Metadata = metadata;
        public static BitmapFrame Create(BitmapSource image) => Create(image, null, null, null);
        public static BitmapFrame Create(BitmapSource image, BitmapSource? thumbnail, BitmapMetadata? metadata, object? colors) => new(image.PixelWidth, image.PixelHeight, image.Format, () => image.Data, null) { From = image };
        internal BitmapSource? From { get; private init; }
    }

    public class BitmapDecoder
    {
        public IReadOnlyList<BitmapFrame> Frames { get; }

        protected BitmapDecoder(Stream stream)
        {
            var codec = SKCodec.Create(SKData.Create(stream)) ?? throw new FormatException("Format inconnu.");
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul);
            Frames = [new(info.Width, info.Height, info.AlphaType == SKAlphaType.Opaque ? PixelFormats.Bgr32 : PixelFormats.Bgra32, () =>
            {
                var pixels = BitmapSource.Buffer(info.BytesSize);
                if (codec.GetPixels(info, Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0)) != SKCodecResult.Success) throw new FormatException("Image abîmée.");
                return pixels;
            }, new BitmapMetadata(codec.EncodedOrigin))];
        }

        public static BitmapDecoder Create(Stream stream, BitmapCreateOptions options, BitmapCacheOption cache) => new(stream);
    }

    public sealed class PngBitmapDecoder : BitmapDecoder
    {
        public PngBitmapDecoder(Stream stream, BitmapCreateOptions options, BitmapCacheOption cache) : base(stream) { if (cache == BitmapCacheOption.OnLoad) _ = Frames[0].Data; }
    }

    public abstract class BitmapEncoder
    {
        public List<BitmapFrame> Frames { get; } = [];
        protected abstract SKData? Encode(SKPixmap pixels);

        public void Save(Stream stream)
        {
            var image = Frames[0].From ?? Frames[0];
            if (image.Format == PixelFormats.Pbgra32) image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0); // mêmes arrondis que partout ailleurs
            using var pixels = image.Skia.PeekPixels();
            using var data = Encode(pixels) ?? throw new InvalidDataException("Image non écrite.");
            data.SaveTo(stream);
        }
    }
    public sealed class PngBitmapEncoder : BitmapEncoder { protected override SKData? Encode(SKPixmap pixels) => pixels.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub | SKPngEncoderFilterFlags.Up, 3)); }
    public sealed class JpegBitmapEncoder : BitmapEncoder
    {
        public int QualityLevel { get; set; } = 75;
        protected override SKData? Encode(SKPixmap pixels) => pixels.Encode(new SKJpegEncoderOptions(QualityLevel, SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore));
    }
}
