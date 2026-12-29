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

public sealed partial record VideoInfo
{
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
        var (width, height) = Shown(type, (int)(size >> 32), (int)(uint)size);
        return new(path, width, height, fps, frames, tracks.Length > 1 && tracks[1].Count > 0);
    }

    /// <summary>En HEVC, Windows annonce la taille codée, multiple de 16 ; la partie à montrer est dite à part.</summary>
    static (int Width, int Height) Shown(IMFMediaType type, int width, int height)
    {
        byte[] area; // MFVideoArea : décalages sur 8 octets, puis largeur et hauteur
        try { area = type.GetBlob(Mf.Aperture); } catch (SharpGenException) { return (width, height); }
        if (area.Length < 16) return (width, height);
        int w = BitConverter.ToInt32(area, 8), h = BitConverter.ToInt32(area, 12);
        return w > 0 && w <= width && h > 0 && h <= height ? (w, h) : (width, height);
    }
}

/// <summary>Écrit la vidéo découpée dans un nouveau fichier : MP4, GIF ou son seul (REC-08, REC-09, REC-12). L'original n'est que lu.</summary>
static unsafe partial class VideoExport
{
    internal const int MostSound = 192; // kbit/s, le plus que propose l'encodeur de Windows

    /// <summary>Réencodée : une vidéo ne peut être coupée telle quelle que toutes les deux secondes.</summary>
    static void Film(VideoInfo video, VideoCut cut, string path, VideoExportOptions options, VideoCoding coding, Action<double> progress, CancellationToken stop)
    {
        var (width, height) = options.SizeOf(video);
        int fps = options.FpsOf(video), next = 0; // rang de la prochaine image écrite
        bool sounds = options.HasSound(video);
        using var source = new Source(video, options.Encoder != EncoderChoice.Software);
        using var file = VideoFile.Open(path, source.Device, width, height, fps, coding, options.Encoder, sounds, fragmented: false);
        using var whole = (width, height) == (video.Width & ~1, video.Height & ~1) ? null : source.NewTexture(ResourceUsage.Default);
        using var scaler = whole is null ? null : new Scaler(source.Device, whole, width, height);
        using var sound = sounds ? Sound(video, cut).GetEnumerator() : null;
        long heard = 0;
        void Hear(long until)
        {
            while (heard < until && sound?.MoveNext() == true) { file.WriteSound(sound.Current, heard); heard += sound.Current.Length / 2; }
        }
        foreach (var (picture, at) in source.Pictures(cut))
        {
            stop.ThrowIfCancellationRequested();
            int first = next;
            while ((long)next * video.Fps / fps < at.To) next++;
            if (next > first)
            {
                VideoFrame? frame;
                for (long since = Environment.TickCount64; (frame = file.Next()) is null; Thread.Sleep(1)) // l'encodeur rattrape son retard
                {
                    stop.ThrowIfCancellationRequested();
                    if (Environment.TickCount64 - since > 30_000) throw new TimeoutException("L'encodeur ne répond plus.");
                }
                source.Copy(picture, whole ?? frame.Texture);
                scaler?.Draw(frame);
                file.Write(frame, first, next - first);
            }
            Hear((long)at.To * SoundTrack.Rate / video.Fps);
            progress((double)at.To / cut.KeptFrames);
        }
        Hear(long.MaxValue);
        file.Finish();
    }

    /// <summary>Le son seul, en M4A.</summary>
    static void Listen(VideoInfo video, VideoCut cut, string path, VideoCoding coding, Action<double> progress, CancellationToken stop)
    {
        using var writer = Mf.Writer(path, fragmented: false, hardware: false, null);
        int stream = VideoFile.AddSound(writer, coding.SoundRate);
        writer.BeginWriting();
        long heard = 0, all = Math.Max(1, (long)cut.KeptFrames * SoundTrack.Rate / video.Fps);
        foreach (var piece in Sound(video, cut))
        {
            stop.ThrowIfCancellationRequested();
            VideoFile.WriteSound(writer, stream, piece, heard);
            heard += piece.Length / 2;
            progress(Math.Min(1, (double)heard / all));
        }
        writer.Finalize();
    }

    /// <summary>Trois images nulle part ailleurs que dans un fichier provisoire.</summary>
    internal static bool Try(VideoFormat format, bool hardware)
    {
        string path = Path.Combine(Path.GetTempPath(), $"crow-{Guid.NewGuid():N}.mp4");
        var (device, winrt) = ScreenCapturer.NewDevice(DeviceCreationFlags.VideoSupport);
        winrt.Dispose();
        try
        {
            using var file = VideoFile.Open(path, device, 640, 360, 30, new VideoCoding(format, 1_000_000), hardware ? EncoderChoice.Hardware : EncoderChoice.Software, withSound: false, fragmented: false);
            for (int i = 0; i < 3; i++) file.Write(file.Next()!, i);
            file.Finish();
            return true;
        }
        finally { device.Dispose(); File.Delete(path); }
    }

    static void Gif(VideoInfo video, VideoCut cut, string path, VideoExportOptions options, Action<double> progress, CancellationToken stop)
    {
        int w = video.Width & ~1, h = video.Height & ~1, fps = options.FpsOf(video);
        var (width, height) = options.SizeOf(video);
        using var source = new Source(video, options.Encoder != EncoderChoice.Software);
        using var texture = source.NewTexture(ResourceUsage.Default);
        using var staging = source.NewTexture(ResourceUsage.Staging);
        using var output = File.Create(path);
        var gif = new GifWriter(output, width, height, options.GifLoop);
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
    }

    /// <summary>Moyenne de Windows, qui garde le texte lisible.</summary>
    static void Reduce(uint[] from, int w, int h, uint[] to, int width, int height)
    {
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, from, w * 4);
        var scaled = new TransformedBitmap(image, new ScaleTransform((double)width / w, (double)height / h));
        scaled.CopyPixels(new Int32Rect(0, 0, Math.Min(width, scaled.PixelWidth), Math.Min(height, scaled.PixelHeight)), to, width * 4, 0);
    }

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
        foreach (var piece in Sound(video, cut, Read)) yield return piece;

        IEnumerable<(long, float[])> Read(long from)
        {
            reader.SetCurrentPosition(from * TimeSpan.TicksPerSecond / SoundTrack.Rate);
            while (true)
            {
                using var sample = reader.ReadSample(SourceReaderIndex.FirstAudioStream, SourceReaderControlFlag.None, out _, out var flags, out _);
                if (flags.HasFlag(SourceReaderFlag.EndOfStream)) yield break;
                if (sample is not null) yield return ((long)Math.Round(sample.SampleTime * (double)SoundTrack.Rate / TimeSpan.TicksPerSecond), Floats(sample));
            }
        }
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
                IMFSample? held = null, sample = null;
                int since = 0;
                try
                {
                    for (bool last = false; !last;)
                    {
                        sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out long time);
                        if (sample is not null && (coded.Pitch == 0 || flags.HasFlag(SourceReaderFlag.CurrentMediaTypeChanged))) ReadSize();
                        last = flags.HasFlag(SourceReaderFlag.EndOfStream);
                        if (sample is null && !last) continue;
                        int rank = sample is null ? range.To : (int)Math.Round(time * (double)video.Fps / TimeSpan.TicksPerSecond);
                        last |= rank >= range.To;
                        // Une image dure jusqu'à la suivante : on ne l'écrit donc qu'en la connaissant.
                        if (held is not null && Math.Max(since, range.From) is var from && Math.Min(rank, range.To) is var to && from < to) yield return (held, new(before + from - range.From, before + to - range.From));
                        held?.Dispose();
                        (held, sample, since) = (sample, null, rank);
                    }
                }
                finally { held?.Dispose(); sample?.Dispose(); } // interrompu, l'image lue d'avance retiendrait toute la carte graphique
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
