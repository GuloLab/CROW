using System.IO;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace Crow.Record;

public enum VideoQuality { Light, Normal, High }

/// <summary>Image de la vidéo en préparation, réutilisée une fois encodée.</summary>
sealed record VideoFrame(ID3D11Texture2D Texture, ID3D11RenderTargetView Luma, ID3D11RenderTargetView Chroma, int Idle);

/// <summary>Fichier vidéo en cours d'écriture : H.264 dans un MP4 fragmenté, lisible même après un arrêt brutal (P-05).</summary>
sealed unsafe class VideoFile : IDisposable
{
    const int Frames = 12; // sans perte avec ce nombre (P-05)
    readonly int width, height, fps;
    readonly IMFDXGIDeviceManager manager;
    readonly IMFSinkWriter writer;
    readonly VideoFrame[] frames;

    /// <summary>L'encodeur de la carte graphique est utilisé.</summary>
    public bool Hardware { get; }

    /// <param name="width">Pair, comme la hauteur.</param>
    /// <param name="hardware">Chercher d'abord l'encodeur de la carte graphique.</param>
    public VideoFile(string path, ID3D11Device device, int width, int height, int fps, VideoQuality quality, bool hardware)
    {
        (this.width, this.height, this.fps) = (width, height, fps);
        manager = MediaFactory.MFCreateDXGIDeviceManager();
        try
        {
            manager.ResetDevice(device).CheckError();
            writer = Mf.Writer(path, fragmented: true, hardware, manager);
            using var output = VideoType(Mf.H264);
            output.Set(Mf.AverageBitrate, Bitrate(width, height, fps, quality));
            output.Set(Mf.Profile, 100u); // High
            output.Set(Mf.KeyFrameEvery, 2u * (uint)fps);
            int stream = writer.AddStream(output);
            using var input = VideoType(Mf.Nv12);
            using var options = Mf.Attributes();
            options.Set(Mf.BFrames, 0u); // elles retardent la vidéo de deux images (P-05)
            writer.SetInputMediaType(stream, input, options);
            writer.BeginWriting();
            Hardware = hardware && IsHardware();
            var description = new Texture2DDescription { Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = Format.NV12, SampleDescription = new(1, 0), BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource };
            frames = [.. Enumerable.Range(0, Frames).Select(_ =>
            {
                var t = device.CreateTexture2D(description);
                ID3D11RenderTargetView Plane(Format format) => device.CreateRenderTargetView(t, new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, format));
                var (luma, chroma) = (Plane(Format.R8_UNorm), Plane(Format.R8G8_UNorm));
                return new VideoFrame(t, luma, chroma, References(t));
            })];
        }
        catch { writer?.Dispose(); manager.Dispose(); throw; }
    }

    /// <summary>Bits par seconde : texte net et défilement fluide en normal.</summary>
    internal static uint Bitrate(int width, int height, int fps, VideoQuality quality) =>
        (uint)Math.Max(1_000_000, (double)width * height * fps * quality switch { VideoQuality.Light => 0.05, VideoQuality.Normal => 0.1, _ => 0.2 });

    IMFMediaType VideoType(Guid format)
    {
        var t = Mf.Type();
        t.Set(Mf.Major, Mf.Video);
        t.Set(Mf.Sub, format);
        t.Set(Mf.FrameSize, (ulong)width << 32 | (uint)height);
        t.Set(Mf.FrameRate, (ulong)fps << 32 | 1);
        t.Set(Mf.PixelShape, 1UL << 32 | 1);
        t.Set(Mf.Interlace, 2u); // image entière
        t.Set(Mf.Range, 2u); // 16 à 235
        t.Set(Mf.Matrix, 1u); // BT.709, dite dans le fichier : sans cela, les lecteurs devinent et les couleurs changent
        t.Set(Mf.Primaries, 2u);
        t.Set(Mf.Transfer, 5u);
        return t;
    }

    bool IsHardware()
    {
        using var ex = writer.QueryInterface<IMFSinkWriterEx>();
        for (int i = 0; ; i++)
        {
            IMFTransform step;
            try { ex.GetTransformForStream(0, i, out _, out step); } catch (SharpGenException) { return false; }
            using (step)
            {
                nint abi = 0;
                ((delegate* unmanaged<nint, nint*, int>)(*(void***)step.NativePointer)[8])(step.NativePointer, &abi); // GetAttributes
                if (abi == 0) continue;
                using var attributes = new IMFAttributes(abi);
                try { if (!string.IsNullOrEmpty(attributes.GetString(Mf.HardwareUrl))) return true; } catch (SharpGenException) { }
            }
        }
    }

    /// <summary>Image libre à dessiner ; null si toutes attendent l'encodeur.</summary>
    public VideoFrame? Next() => Array.Find(frames, f => References(f.Texture) <= f.Idle);

    static int References(ID3D11Texture2D t) { Marshal.AddRef(t.NativePointer); return Marshal.Release(t.NativePointer); }

    /// <param name="index">Rang dans la vidéo. Un rang sauté prolonge l'image d'avant.</param>
    public void Write(VideoFrame frame, long index)
    {
        // Tampon neuf à chaque fois : gardé, il rendrait l'image précédente à l'encodeur logiciel (P-05).
        using var buffer = Mf.BufferOf(frame.Texture, width * height * 3 / 2);
        using var sample = Mf.Sample();
        sample.AddBuffer(buffer);
        long start = index * 10_000_000 / fps;
        sample.SampleTime = start;
        sample.SampleDuration = (index + 1) * 10_000_000 / fps - start;
        writer.WriteSample(0, sample);
    }

    /// <summary>Attend la fin de l'encodage et ferme le fichier.</summary>
    public void Finish() => writer.Finalize();

    public void Dispose()
    {
        writer.Dispose();
        foreach (var f in frames) { f.Luma.Dispose(); f.Chroma.Dispose(); f.Texture.Dispose(); }
        manager.Dispose();
    }

    /// <summary>Recopie sans réencoder dans un MP4 ordinaire : la durée annoncée devient juste. La copie est comparée à l'original.</summary>
    /// <exception cref="IOException">Copie incomplète.</exception>
    public static void Remux(string from, string to)
    {
        using (var reader = Mf.Reader(from))
        using (var type = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0))
        using (var writer = Mf.Writer(to, fragmented: false, hardware: false, null))
        {
            int stream = writer.AddStream(type);
            writer.SetInputMediaType(stream, type, null);
            writer.BeginWriting();
            foreach (var sample in Samples(reader)) writer.WriteSample(stream, sample);
            writer.Finalize();
        }
        var (a, b) = (Length(from), Length(to));
        if (a.Frames != b.Frames || Math.Abs(a.End - b.End) > 100_000) throw new IOException("Copie incomplète."); // 10 ms : les durées sont arrondies
    }

    /// <summary>Nombre d'images et fin de la dernière, en unités de 100 ns, sans décoder.</summary>
    public static (int Frames, long End) Length(string path)
    {
        using var reader = Mf.Reader(path);
        var (count, end) = (0, 0L);
        foreach (var sample in Samples(reader)) { count++; end = Math.Max(end, sample.SampleTime + sample.SampleDuration); }
        return (count, end);
    }

    static IEnumerable<IMFSample> Samples(IMFSourceReader reader)
    {
        while (true)
        {
            using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out _);
            if (sample is not null) yield return sample;
            if (flags.HasFlag(SourceReaderFlag.EndOfStream)) yield break;
        }
    }
}
