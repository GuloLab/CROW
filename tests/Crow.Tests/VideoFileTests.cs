using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Crow.Capture;
using Crow.Record;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.MediaFoundation;
using Xunit;

namespace Crow.Tests;

/// <summary>Vidéos fabriquées sans filmer l'écran, puis relues image par image.</summary>
public sealed unsafe class VideoFileTests(ITestOutputHelper output) : IDisposable
{
    const int Cell = 20;
    readonly string folder = Directory.CreateTempSubdirectory("crow-video-").FullName;
    readonly ID3D11Device device = TestDevice.New(DeviceCreationFlags.VideoSupport);

    public void Dispose() { device.Dispose(); Directory.Delete(folder, recursive: true); }

    static readonly Color4[] Colors = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), new(1, 1, 1), new(0, 0, 0), new(0.5f, 0.5f, 0.5f), new(1, 0.69f, 0)];

    /// <summary>Le numéro de l'image en cases noires et blanches sur la première ligne, des couleurs témoins en dessous.</summary>
    ID3D11ShaderResourceView Paint(ID3D11Texture2D picture, ID3D11RenderTargetView view, int number)
    {
        using var context = device.ImmediateContext.QueryInterface<ID3D11DeviceContext1>();
        context.ClearRenderTargetView(view, new Color4(0.2f, 0.2f, 0.2f, 1));
        for (int b = 0; b < 8; b++) context.ClearView(view, (number >> b & 1) != 0 ? new Color4(1, 1, 1, 1) : new Color4(0, 0, 0, 1), [new Vortice.RawRect(b * Cell, 0, (b + 1) * Cell, Cell)]);
        for (int c = 0; c < Colors.Length; c++) context.ClearView(view, Colors[c], [new Vortice.RawRect(c * 40, 100, c * 40 + 40, 140)]);
        return device.CreateShaderResourceView(picture);
    }

    string Film(bool hardware, int fps, int width, int height, int count, out bool usedHardware, Func<int, bool>? skipped = null)
    {
        string path = Path.Combine(folder, "essai.part.mp4");
        using var file = new VideoFile(path, device, width, height, fps, VideoQuality.Normal, hardware);
        usedHardware = file.Hardware;
        using var compositor = new Compositor(device, width, height);
        using var picture = device.CreateTexture2D(compositor.Canvas.Description);
        using var view = device.CreateRenderTargetView(picture);
        for (int n = 0; n < count; n++)
        {
            if (skipped?.Invoke(n) == true) continue;
            VideoFrame? frame;
            while ((frame = file.Next()) is null) Thread.Sleep(1);
            using var image = Paint(picture, view, n);
            compositor.Draw(frame, [(image, new(0, 0, width, height), 0)]);
            file.Write(frame, n);
        }
        file.Finish();
        return path;
    }

    [Theory]
    [InlineData(true, 60, 1920, 1080)]
    [InlineData(false, 30, 1280, 720)]
    [InlineData(true, 30, 320, 240)]
    [InlineData(false, 60, 302, 198)]
    [InlineData(true, 60, 1398, 502)]
    public void Every_frame_is_in_its_place_with_its_colors(bool hardware, int fps, int width, int height)
    {
        string part = Film(hardware, fps, width, height, 90, out bool used), path = Path.Combine(folder, "essai.mp4");
        output.WriteLine($"encodeur de la carte graphique : {used}");
        if (!hardware) Assert.False(used);
        VideoFile.Remux(part, path);
        var (frames, end) = VideoFile.Length(path);
        output.WriteLine($"fin {end / 1e7} s, avant la copie {VideoFile.Length(part).End / 1e7} s");
        Assert.Equal(90, frames);

        using var reader = Mf.Reader(path);
        using (var type = Mf.Type())
        {
            type.Set(Mf.Major, Mf.Video);
            type.Set(Mf.Sub, Mf.Nv12);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
        }
        int number = 0, pitch = 0, rows = 0;
        while (true)
        {
            using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out long time);
            if (number == 0) // la taille codée, multiple de 16, n'est connue qu'à la première image
            {
                using var current = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
                ulong size = current.GetUInt64(Mf.FrameSize);
                (pitch, rows) = ((int)(size >> 32), (int)(uint)size);
                Assert.Equal(1u, current.GetUInt32(Mf.Matrix)); // BT.709, annoncée aux lecteurs
            }
            if (sample is not null)
            {
                using var buffer = sample.ConvertToContiguousBuffer();
                buffer.Lock(out nint data, out _, out _);
                byte* p = (byte*)data;
                int read = Enumerable.Range(0, 8).Sum(b => p[pitch * (Cell / 2) + b * Cell + Cell / 2] > 127 ? 1 << b : 0);
                Assert.Equal(number, read);
                Assert.Equal(number * 10_000_000.0 / fps, time, 10_000.0); // à 1 ms près
                if (number == 45)
                    foreach (var (i, c) in Colors.Index())
                    {
                        int x = i * 40 + 20, y = 120, uv = pitch * rows + y / 2 * pitch + x / 2 * 2;
                        float luma = 0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B;
                        int[] wanted = [.. new[] { 16 + 219 * luma, 128 + 224 * (c.B - luma) / 1.8556f, 128 + 224 * (c.R - luma) / 1.5748f }.Select(v => (int)MathF.Round(v))], got = [p[y * pitch + x], p[uv], p[uv + 1]];
                        output.WriteLine($"{c} : attendu {string.Join(" ", wanted)}, lu {string.Join(" ", got)}");
                        Assert.All(wanted.Zip(got), v => Assert.InRange(v.Second, v.First - 4, v.First + 4));
                    }
                buffer.Unlock();
                number++;
            }
            if (flags.HasFlag(SourceReaderFlag.EndOfStream)) break;
        }
        Assert.Equal(90, number);
        Assert.Equal(90.0 / fps, end / 1e7, 0.001);
    }

    /// <summary>Un ordinateur trop lent saute des images : les autres restent à leur heure.</summary>
    [Fact]
    public void Skipped_frames_do_not_shift_the_others()
    {
        static bool Skipped(int n) => n % 4 == 3;
        string part = Film(false, 30, 640, 360, 240, out _, Skipped), path = Path.Combine(folder, "essai.mp4");
        VideoFile.Remux(part, path);
        using var reader = Mf.Reader(path);
        var times = new List<long>();
        for (var flags = SourceReaderFlag.None; !flags.HasFlag(SourceReaderFlag.EndOfStream);)
            using (var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out flags, out long time))
                if (sample is not null) times.Add(time);
        long[] wanted = [.. Enumerable.Range(0, 240).Where(n => !Skipped(n)).Select(n => n * 10_000_000L / 30)];
        Assert.Equal(wanted.Length, times.Count);
        Assert.All(wanted.Zip(times), t => Assert.InRange(t.Second, t.First - 10_000, t.First + 10_000)); // à 1 ms près
    }

    [Fact]
    public void A_misplaced_fragment_is_put_back()
    {
        Assert.Equal(0, VideoFile.Placed(0, null));
        Assert.Equal(8_999_999, VideoFile.Placed(10_000_000, 8_999_999)); // Windows Server 2025 : l'heure de l'image clé, donnée à tout le fragment
        Assert.Equal(9_000_000, VideoFile.Placed(9_000_000, 8_999_999)); // arrondi
    }

    ID3D11Texture2D Texture<T>(T[] pixels, int width, Format format) where T : unmanaged
    {
        fixed (T* p = pixels)
            return device.CreateTexture2D(new Texture2DDescription { Width = (uint)width, Height = 1, MipLevels = 1, ArraySize = 1, Format = format, SampleDescription = new(1, 0), BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget },
                [new SubresourceData(p, (uint)(width * format.GetBitsPerPixel() / 8))]);
    }

    uint[] Read(ID3D11Texture2D texture)
    {
        var d = texture.Description;
        (d.Usage, d.BindFlags, d.CPUAccessFlags) = (ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read);
        using var copy = device.CreateTexture2D(d);
        device.ImmediateContext.CopyResource(copy, texture);
        var map = device.ImmediateContext.Map(copy, 0, MapMode.Read);
        var pixels = new Span<uint>((void*)map.DataPointer, (int)d.Width).ToArray();
        device.ImmediateContext.Unmap(copy, 0);
        return pixels;
    }

    uint[] Compose(ID3D11Texture2D source, int width, Viewport place, float white)
    {
        using var compositor = new Compositor(device, width, 1);
        using var image = device.CreateShaderResourceView(source);
        compositor.Draw(null, [(image, place, white)]);
        return Read(compositor.Canvas);
    }

    /// <summary>Une vidéo et une image fixe du même écran HDR ont les mêmes couleurs.</summary>
    [Fact]
    public void Hdr_colors_match_still_images()
    {
        const int N = 4096;
        const float White = 3.2f;
        var random = new Random(11);
        var pixels = new Half[N * 4];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (Half)(i % 4 == 3 ? 1 : random.NextDouble() * (i < N ? 14 : 3.2) - 0.2);
        var expected = new uint[N];
        new HdrToSdr(White).Convert(pixels, expected);
        fixed (Half* p = pixels)
        {
            using var image = device.CreateTexture2D(new Texture2DDescription { Width = N, Height = 1, MipLevels = 1, ArraySize = 1, Format = Format.R16G16B16A16_Float, SampleDescription = new(1, 0), BindFlags = BindFlags.ShaderResource }, [new SubresourceData(p, N * 8)]);
            var got = Compose(image, N, new(0, 0, N, 1), White);
            for (int i = 0; i < N; i++)
                for (int shift = 0; shift < 24; shift += 8)
                    Assert.InRange((int)(got[i] >> shift & 255), (int)(expected[i] >> shift & 255) - 1, (int)(expected[i] >> shift & 255) + 1);
        }
    }

    [Fact]
    public void Pixels_are_untouched_at_full_size_and_the_rest_is_black()
    {
        var random = new Random(5);
        uint[] pixels = [.. Enumerable.Range(0, 64).Select(_ => 0xFF000000 | (uint)random.Next(1 << 24))];
        using var source = Texture(pixels, 64, Format.B8G8R8A8_UNorm);
        Assert.Equal(pixels[10..42], Compose(source, 32, new(-10, 0, 64, 1), 0)); // zone à l'intérieur d'un écran
        Assert.Equal([.. Enumerable.Repeat(0xFF000000, 8), .. pixels, .. Enumerable.Repeat(0xFF000000, 8)], Compose(source, 80, new(8, 0, 64, 1), 0)); // fenêtre rétrécie
    }

    /// <summary>Le cadre entoure la zone sans la couvrir ; il passe à l'intérieur là où elle touche le bord de son écran.</summary>
    [Fact]
    public void Frame_goes_around_the_zone()
    {
        PixelRect[] displays = [new(0, 0, 1920, 1080), new(1920, 0, 1920, 1080)];
        var zone = new PixelRect(100, 200, 300, 150);
        var sides = Crow.Overlay.RecordingFrame.Sides(zone, displays, 4);
        Assert.Equal(new PixelRect(96, 196, 308, 158), sides.Aggregate((a, b) => a.Union(b)));
        Assert.All(sides, s => Assert.True(s.Intersect(zone).IsEmpty));
        Assert.Equal(displays[0], Crow.Overlay.RecordingFrame.Sides(displays[0], displays, 4).Aggregate((a, b) => a.Union(b))); // ne déborde pas sur l'écran voisin
        Assert.Equal(new PixelRect(1896, 0, 108, 64), Crow.Overlay.RecordingFrame.Sides(new(1900, 0, 100, 60), displays, 4).Aggregate((a, b) => a.Union(b))); // à cheval, en haut
        Assert.All(Crow.Overlay.RecordingFrame.Sides(new(5, 5, 1, 1), displays, 4), s => Assert.False(s.IsEmpty));
    }

    [Theory]
    [InlineData(2560, 1440, 60, 2560, 1440)]
    [InlineData(3840, 2160, 60, 3840, 2160)]
    [InlineData(4096, 2304, 30, 4096, 2304)]
    [InlineData(4096, 2304, 60, 3950, 2220)] // trop de blocs par seconde pour le niveau 5.2
    [InlineData(801, 601, 60, 800, 600)] // un pixel coupé plutôt que tout réduire
    [InlineData(8560, 1440, 60, 4096, 688)] // trois écrans
    [InlineData(21, 13, 60, 160, 96)] // bandes noires
    public void Size_suits_the_encoder(int width, int height, int fps, int videoWidth, int videoHeight)
    {
        Assert.Equal((videoWidth, videoHeight), Recorder.SizeOf(width, height, fps));
        var place = Recorder.PlaceIn(new(-500, 40, width, height), new(-500, 40, width, height), videoWidth, videoHeight);
        Assert.InRange(place.Width, 0, videoWidth + 1);
        Assert.InRange(place.Height, 0, videoHeight + 1);
        Assert.InRange(place.X - (videoWidth - place.Width - place.X), -2, 2); // centré
        if (width < 2000) Assert.Equal(width, place.Width); // taille réelle
    }
}
