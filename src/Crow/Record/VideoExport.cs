using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.MediaFoundation;

namespace Crow.Record;

/// <summary>Léger, normal ou grand : largeur et images par seconde.</summary>
public enum GifSize { Small, Normal, Large }

/// <param name="Frames">À cadence constante ; une image perdue à l'enregistrement compte, la précédente étant prolongée.</param>
public sealed record VideoInfo(string Path, int Width, int Height, int Fps, int Frames, bool HasSound)
{
    public TimeSpan TimeOf(int frame) => TimeSpan.FromTicks(frame * TimeSpan.TicksPerSecond / Fps);

    /// <exception cref="Exception">Fichier illisible, ou sans image.</exception>
    public static VideoInfo Read(string path)
    {
        var tracks = VideoFile.Measure(path);
        using var reader = Mf.Reader(path);
        using var type = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0);
        ulong size = type.GetUInt64(Mf.FrameSize), rate = type.GetUInt64(Mf.FrameRate);
        int fps = Math.Max(1, (int)Math.Round((double)(rate >> 32) / Math.Max(1, (uint)rate)));
        int frames = (int)Math.Round(tracks[0].End * (double)fps / TimeSpan.TicksPerSecond);
        if (frames <= 0) throw new InvalidDataException("Vidéo sans image.");
        return new(path, (int)(size >> 32), (int)(uint)size, fps, frames, tracks.Length > 1 && tracks[1].Count > 0);
    }
}

/// <summary>Écrit la vidéo découpée dans un nouveau fichier, en MP4 (REC-08) ou en GIF (REC-09). L'original n'est que lu.</summary>
static unsafe class VideoExport
{
    const int Fade = SoundTrack.Rate / 200; // 5 ms : un son coupé net claque

    public static (int Width, int Fps) Of(GifSize size) => size switch { GifSize.Small => (480, 10), GifSize.Normal => (800, 10), _ => (1200, 15) };

    /// <summary>Réencodée : une vidéo ne peut être coupée telle quelle que toutes les deux secondes.</summary>
    /// <param name="progress">De 0 à 1.</param>
    public static void ToMp4(VideoInfo video, VideoCut cut, string path, VideoQuality quality, Action<double> progress, CancellationToken stop, bool hardware = true) => Write(path, temporary =>
    {
        using var source = new Source(video, hardware);
        using var file = VideoFile.Open(temporary, source.Device, video.Width & ~1, video.Height & ~1, video.Fps, quality, hardware, video.HasSound, fragmented: false);
        using var sound = video.HasSound ? Sound(video, cut).GetEnumerator() : null;
        long heard = 0;
        void Hear(long until)
        {
            while (heard < until && sound?.MoveNext() == true) { file.WriteSound(sound.Current, heard); heard += sound.Current.Length / 2; }
        }
        foreach (var (picture, at) in source.Pictures(cut))
        {
            stop.ThrowIfCancellationRequested();
            VideoFrame? frame;
            while ((frame = file.Next()) is null) Thread.Sleep(1); // l'encodeur rattrape son retard
            source.Copy(picture, frame.Texture);
            file.Write(frame, at.From, at.Count);
            Hear((long)at.To * SoundTrack.Rate / video.Fps);
            progress((double)at.To / cut.KeptFrames);
        }
        Hear(long.MaxValue);
        file.Finish();
    });

    public static void ToGif(VideoInfo video, VideoCut cut, string path, GifSize size, Action<double> progress, CancellationToken stop, bool hardware = true) => Write(path, temporary =>
    {
        var (most, fps) = Of(size);
        int w = video.Width & ~1, h = video.Height & ~1, width = Math.Min(most, w), height = Math.Max(1, (int)Math.Round((double)h * width / w));
        using var source = new Source(video, hardware);
        using var texture = source.NewTexture(ResourceUsage.Default);
        using var staging = source.NewTexture(ResourceUsage.Staging);
        using var output = File.Create(temporary);
        var gif = new GifWriter(output, width, height);
        var (whole, small) = (new uint[w * h], new uint[width * height]);
        int next = 0; // rang de la prochaine image du GIF
        foreach (var (picture, at) in source.Pictures(cut))
        {
            stop.ThrowIfCancellationRequested();
            if ((long)next * video.Fps / fps >= at.To) continue;
            source.Copy(picture, texture);
            source.Read(texture, staging, whole);
            if (width == w) whole.CopyTo(small, 0); else Reduce(whole, w, h, small, width, height);
            gif.Add(small, next * 100 / fps);
            while ((long)next * video.Fps / fps < at.To) next++;
            progress((double)at.To / cut.KeptFrames);
        }
        gif.Finish((int)(cut.KeptFrames * 100L / video.Fps));
    });

    /// <summary>Le nom final n'apparaît qu'une fois le fichier complet.</summary>
    static void Write(string path, Action<string> write)
    {
        string temporary = path + ".tmp" + Path.GetExtension(path);
        try
        {
            write(temporary);
            File.Move(temporary, path);
        }
        catch { try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; }
    }

    /// <summary>Moyenne de Windows, qui garde le texte lisible.</summary>
    static void Reduce(uint[] from, int w, int h, uint[] to, int width, int height)
    {
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, from, w * 4);
        var scaled = new TransformedBitmap(image, new ScaleTransform((double)width / w, (double)height / h));
        scaled.CopyPixels(new Int32Rect(0, 0, Math.Min(width, scaled.PixelWidth), Math.Min(height, scaled.PixelHeight)), to, width * 4, 0);
    }

    /// <summary>Son gardé, bout à bout, en morceaux de gauche et droite alternées. Ce qui manque est en silence : il finit avec l'image.</summary>
    static IEnumerable<float[]> Sound(VideoInfo video, VideoCut cut)
    {
        using var reader = Mf.Reader(video.Path);
        using (var type = Mf.Type())
        {
            type.Set(Mf.Major, Mf.Audio);
            type.Set(Mf.Sub, Mf.Float);
            type.Set(Mf.SampleRate, (uint)SoundTrack.Rate);
            type.Set(Mf.Channels, 2u);
            type.Set(Mf.SampleBits, 32u);
            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(SourceReaderIndex.FirstAudioStream, true);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstAudioStream, type);
        }
        foreach (var range in cut.Kept)
        {
            long from = (long)range.From * SoundTrack.Rate / video.Fps, to = (long)range.To * SoundTrack.Rate / video.Fps, at = from;
            float Level(long p) => Math.Min(range.From == 0 ? 1 : Math.Min(1, (p - from + 1f) / Fade), range.To == video.Frames ? 1 : Math.Min(1, (float)(to - p) / Fade));
            reader.SetCurrentPosition(Math.Max(0, from * TimeSpan.TicksPerSecond / SoundTrack.Rate - TimeSpan.TicksPerSecond / 10)); // un bloc d'AAC s'appuie sur le précédent
            while (at < to)
            {
                using var sample = reader.ReadSample(SourceReaderIndex.FirstAudioStream, SourceReaderControlFlag.None, out _, out var flags, out _);
                if (flags.HasFlag(SourceReaderFlag.EndOfStream)) break;
                if (sample is null) continue;
                long start = (long)Math.Round(sample.SampleTime * (double)SoundTrack.Rate / TimeSpan.TicksPerSecond);
                var data = Floats(sample);
                if (start > at) { long gap = Math.Min(start, to) - at; foreach (var s in Silence(gap)) yield return s; at += gap; }
                int skip = (int)Math.Min(at - start, data.Length / 2), take = (int)Math.Min(data.Length / 2 - skip, to - at);
                if (take <= 0) continue;
                var piece = data[(skip * 2)..((skip + take) * 2)];
                for (int i = 0; i < take; i++) { float level = Level(at + i); piece[i * 2] *= level; piece[i * 2 + 1] *= level; }
                yield return piece;
                at += take;
            }
            foreach (var s in Silence(to - at)) yield return s;
        }
    }

    static IEnumerable<float[]> Silence(long samples)
    {
        for (; samples > 0; samples -= SoundTrack.Rate) yield return new float[Math.Min(samples, SoundTrack.Rate) * 2];
    }

    static float[] Floats(IMFSample sample)
    {
        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out nint data, out _, out int length);
        try { return new Span<float>((void*)data, length / 4).ToArray(); } finally { buffer.Unlock(); }
    }

    /// <summary>Images de l'original, décodées par la carte graphique si elle le peut.</summary>
    /// <summary>Le fichier annonce la taille de ses images : la croire ferait lire au-delà de celle qu'il contient.</summary>
    internal static bool Fits(long length, int pitch, int rows, int width, int height) => pitch >= width && rows >= height && length >= ((long)rows + height / 2 - 1) * pitch + width;

    sealed class Source : IDisposable
    {
        readonly VideoInfo video;
        readonly IMFDXGIDeviceManager? manager;
        readonly IMFSourceReader reader;
        readonly int width, height;
        ID3D11Texture2D? upload;
        (int Pitch, int Rows) coded; // multiple de 16, connue à la première image

        public ID3D11Device Device { get; }

        public Source(VideoInfo video, bool hardware)
        {
            (this.video, width, height) = (video, video.Width & ~1, video.Height & ~1);
            (Device, var winrt) = ScreenCapturer.NewDevice(DeviceCreationFlags.VideoSupport);
            winrt.Dispose();
            if (hardware) { manager = MediaFactory.MFCreateDXGIDeviceManager(); manager.ResetDevice(Device).CheckError(); }
            reader = Mf.Reader(video.Path, manager);
            using var type = Mf.Type();
            type.Set(Mf.Major, Mf.Video);
            type.Set(Mf.Sub, Mf.Nv12);
            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
        }

        /// <summary>Images gardées et les rangs qu'elles couvrent dans la vidéo découpée. Une image n'est valable que jusqu'à la suivante.</summary>
        public IEnumerable<(IMFSample Picture, FrameRange At)> Pictures(VideoCut cut)
        {
            int before = 0; // images gardées avant ce passage
            foreach (var range in cut.Kept)
            {
                reader.SetCurrentPosition(video.TimeOf(range.From).Ticks); // reprend à l'image complète qui précède
                IMFSample? held = null;
                int since = 0;
                try
                {
                    for (bool last = false; !last;)
                    {
                        var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out long time);
                        if (sample is not null && (coded.Pitch == 0 || flags.HasFlag(SourceReaderFlag.CurrentMediaTypeChanged))) ReadSize();
                        last = flags.HasFlag(SourceReaderFlag.EndOfStream);
                        if (sample is null && !last) continue;
                        int rank = sample is null ? range.To : (int)Math.Round(time * (double)video.Fps / TimeSpan.TicksPerSecond);
                        last |= rank >= range.To;
                        // Une image dure jusqu'à la suivante : on ne l'écrit donc qu'en la connaissant.
                        if (held is not null && Math.Max(since, range.From) is var from && Math.Min(rank, range.To) is var to && from < to) yield return (held, new(before + from - range.From, before + to - range.From));
                        held?.Dispose();
                        (held, since) = (sample, rank);
                    }
                }
                finally { held?.Dispose(); }
                before += range.Count;
            }
        }

        void ReadSize()
        {
            using var type = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
            ulong size = type.GetUInt64(Mf.FrameSize);
            coded = ((int)(size >> 32), (int)(uint)size);
        }

        public ID3D11Texture2D NewTexture(ResourceUsage usage, CpuAccessFlags access = CpuAccessFlags.Read) => Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = Format.NV12, SampleDescription = new(1, 0), Usage = usage,
            BindFlags = usage == ResourceUsage.Default ? BindFlags.ShaderResource : BindFlags.None, CPUAccessFlags = usage == ResourceUsage.Default ? CpuAccessFlags.None : access,
        });

        public void Copy(IMFSample picture, ID3D11Texture2D to)
        {
            var box = new Box(0, 0, 0, width, height, 1);
            using var buffer = picture.GetBufferByIndex(0);
            using var shared = buffer.QueryInterfaceOrNull<IMFDXGIBuffer>();
            if (shared is not null)
            {
                using var texture = new ID3D11Texture2D(shared.GetResource(typeof(ID3D11Texture2D).GUID));
                Device.ImmediateContext.CopySubresourceRegion(to, 0, 0, 0, 0, texture, (uint)shared.SubresourceIndex, box);
                return;
            }
            upload ??= NewTexture(ResourceUsage.Staging, CpuAccessFlags.Write);
            using var whole = picture.ConvertToContiguousBuffer();
            whole.Lock(out nint data, out _, out int length);
            try
            {
                if (!Fits(length, coded.Pitch, coded.Rows, width, height)) throw new InvalidDataException("Image plus petite qu'annoncé.");
                var map = Device.ImmediateContext.Map(upload, 0, MapMode.Write);
                for (int y = 0; y < height * 3 / 2; y++)
                    new Span<byte>((byte*)data + (nint)(y < height ? y : coded.Rows + y - height) * coded.Pitch, width).CopyTo(new((byte*)map.DataPointer + y * (nint)map.RowPitch, width));
                Device.ImmediateContext.Unmap(upload, 0);
            }
            finally { whole.Unlock(); }
            Device.ImmediateContext.CopySubresourceRegion(to, 0, 0, 0, 0, upload, 0, box);
        }

        /// <summary>Pixels BGRA, depuis le BT.709 de 16 à 235 qu'écrit CROW.</summary>
        public void Read(ID3D11Texture2D from, ID3D11Texture2D staging, uint[] pixels)
        {
            Device.ImmediateContext.CopyResource(staging, from);
            var map = Device.ImmediateContext.Map(staging, 0, MapMode.Read);
            byte* data = (byte*)map.DataPointer;
            nint pitch = (nint)map.RowPitch;
            Parallel.For(0, height, y =>
            {
                byte* luma = data + y * pitch, chroma = data + (height + y / 2) * pitch;
                static uint Byte(int v) => (uint)Math.Clamp(v + 32768 >> 16, 0, 255);
                for (int x = 0; x < width; x++)
                {
                    int l = (luma[x] - 16) * 76309, u = chroma[x & ~1] - 128, v = chroma[x | 1] - 128;
                    pixels[y * width + x] = 0xFF000000 | Byte(l + 117489 * v) << 16 | Byte(l - 13975 * u - 34925 * v) << 8 | Byte(l + 138438 * u);
                }
            });
            Device.ImmediateContext.Unmap(staging, 0);
        }

        public void Dispose()
        {
            reader.Dispose();
            upload?.Dispose();
            manager?.Dispose();
            Device.ImmediateContext.Flush();
            Device.Dispose();
        }
    }
}
