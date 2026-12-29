using System.IO;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace Crow.Record;

/// <summary>Image de la vidéo en préparation, réutilisée une fois encodée.</summary>
sealed record VideoFrame(ID3D11Texture2D Texture, ID3D11RenderTargetView Luma, ID3D11RenderTargetView Chroma, int Idle);

/// <summary>Fichier vidéo en cours d'écriture : H.264, ou un autre codec pour un export, dans un MP4 fragmenté, lisible même après un arrêt brutal (P-05).</summary>
sealed unsafe partial class VideoFile : IDisposable
{
    const int Frames = 13; // douze pour l'encodeur, sans perte avec ce nombre (P-05), et celle qui attend la suivante
    /// <summary>Un seul encodeur s'ouvre ou se ferme à la fois : le pilote Intel fait planter tout le programme si deux le font ensemble.</summary>
    static readonly Lock Driver = new();
    readonly int width, height, fps;
    readonly IMFDXGIDeviceManager manager;
    readonly IMFSinkWriter writer;
    readonly VideoFrame[] frames;
    readonly int sound = -1;
    IMFSample? waiting;

    /// <summary>L'encodeur de la carte graphique est utilisé.</summary>
    public bool Hardware { get; }

    /// <param name="width">Pair, comme la hauteur.</param>
    /// <param name="hardware">Chercher d'abord l'encodeur de la carte graphique.</param>
    /// <param name="withSound">Ajouter une piste AAC, 48 kHz stéréo.</param>
    /// <param name="fragmented">Lisible même après un arrêt brutal ; inutile si l'original existe encore.</param>
    public VideoFile(string path, ID3D11Device device, int width, int height, int fps, VideoQuality quality, bool hardware, bool withSound = false, bool fragmented = true)
        : this(path, device, width, height, fps, new VideoCoding(VideoFormat.H264, Bitrate(width, height, fps, quality)), hardware, withSound, fragmented) { }

    public VideoFile(string path, ID3D11Device device, int width, int height, int fps, VideoCoding coding, bool hardware, bool withSound, bool fragmented)
    {
        (this.width, this.height, this.fps) = (width, height, fps);
        manager = MediaFactory.MFCreateDXGIDeviceManager();
        Driver.Enter();
        try
        {
            manager.ResetDevice(device).CheckError();
            writer = Mf.Writer(path, fragmented, hardware, manager);
            using var output = VideoType(coding.Format switch { VideoFormat.Hevc => Mf.Hevc, VideoFormat.Av1 => Mf.Av1, _ => Mf.H264 });
            output.Set(Mf.AverageBitrate, coding.Bits);
            output.Set(Mf.Profile, coding.Format == VideoFormat.H264 ? 100u : 1u); // High, ou Main
            output.Set(Mf.KeyFrameEvery, 2u * (uint)fps);
            int stream = writer.AddStream(output);
            using var input = VideoType(Mf.Nv12);
            using var options = Mf.Attributes();
            options.Set(Mf.BFrames, 0u); // elles retardent la vidéo de deux images (P-05)
            if (coding.Quality is { } level) { options.Set(Mf.RateControl, 3u); options.Set(Mf.Quality, (uint)level); } // qualité constante
            writer.SetInputMediaType(stream, input, options);
            if (withSound) sound = AddSound(writer, coding.SoundRate);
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
        finally { Driver.Exit(); }
    }

    /// <summary>Avec l'encodeur de la carte graphique s'il est demandé et disponible, sinon avec celui de Windows.</summary>
    public static VideoFile Open(string path, ID3D11Device device, int width, int height, int fps, VideoQuality quality, bool hardware, bool withSound, bool fragmented = true) =>
        Open(path, device, width, height, fps, new VideoCoding(VideoFormat.H264, Bitrate(width, height, fps, quality)), hardware ? EncoderChoice.Auto : EncoderChoice.Software, withSound, fragmented);

    /// <exception cref="NotSupportedException">La carte graphique est exigée, et ne sait pas.</exception>
    public static VideoFile Open(string path, ID3D11Device device, int width, int height, int fps, VideoCoding coding, EncoderChoice encoder, bool withSound, bool fragmented)
    {
        if (encoder != EncoderChoice.Software)
            try
            {
                var file = new VideoFile(path, device, width, height, fps, coding, hardware: true, withSound, fragmented);
                if (file.Hardware || encoder == EncoderChoice.Auto) return file;
                file.Dispose();
                throw new NotSupportedException("Aucun encodeur de carte graphique.");
            }
            catch (Exception e) when (encoder == EncoderChoice.Auto) { Shell.Log.Error("Encodeur de la carte graphique, repli logiciel", e); }
        return new(path, device, width, height, fps, coding, hardware: false, withSound, fragmented);
    }

    /// <summary>Piste AAC, 48 kHz stéréo ; rend son rang.</summary>
    /// <param name="rate">En kbit/s : 96, 128, 160 ou 192, rien d'autre avec l'encodeur de Windows.</param>
    internal static int AddSound(IMFSinkWriter writer, int rate)
    {
        using var aac = SoundType(Mf.Aac, (uint)rate * 125);
        using var pcm = SoundType(Mf.Pcm, SoundTrack.Rate * 4);
        pcm.Set(Mf.BlockSize, 4u);
        int stream = writer.AddStream(aac);
        writer.SetInputMediaType(stream, pcm, null);
        return stream;
    }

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

    static IMFMediaType SoundType(Guid format, uint bytesPerSecond)
    {
        var t = Mf.Type();
        t.Set(Mf.Major, Mf.Audio);
        t.Set(Mf.Sub, format);
        t.Set(Mf.SampleBits, 16u);
        t.Set(Mf.SampleRate, (uint)SoundTrack.Rate);
        t.Set(Mf.Channels, 2u);
        t.Set(Mf.BytesPerSecond, bytesPerSecond);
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
    /// <param name="count">Nombre de rangs qu'elle couvre.</param>
    public void Write(VideoFrame frame, long index, int count = 1)
    {
        // Tampon neuf à chaque fois : gardé, il rendrait l'image précédente à l'encodeur logiciel (P-05).
        using var buffer = Mf.BufferOf(frame.Texture, width * height * 3 / 2);
        long start = index * 10_000_000 / fps;
        Send(start);
        waiting = Mf.Sample();
        waiting.AddBuffer(buffer);
        waiting.SampleTime = start;
        waiting.SampleDuration = (index + count) * 10_000_000 / fps - start;
    }

    /// <summary>Envoie l'image gardée. Elle dure jusqu'à la suivante : sans cela, un rang sauté entre deux fragments décalerait la suite.</summary>
    void Send(long? until)
    {
        if (waiting is not { } sample) return;
        waiting = null; // même si l'écriture échoue
        using (sample)
        {
            if (until is { } end) sample.SampleDuration = end - sample.SampleTime;
            writer.WriteSample(0, sample);
        }
    }

    /// <param name="mix">Gauche et droite alternées ; ce qui dépasse 1 est écrêté.</param>
    /// <param name="from">Rang du premier échantillon dans la vidéo. Les blocs se suivent sans trou.</param>
    public void WriteSound(ReadOnlySpan<float> mix, long from) => WriteSound(writer, sound, mix, from);

    internal static void WriteSound(IMFSinkWriter writer, int stream, ReadOnlySpan<float> mix, long from)
    {
        static long At(long rank) => rank * 10_000_000 / SoundTrack.Rate;
        using var buffer = MediaFactory.MFCreateMemoryBuffer(mix.Length * 2);
        buffer.Lock(out nint data, out _, out _);
        var samples = new Span<short>((void*)data, mix.Length);
        for (int i = 0; i < mix.Length; i++) samples[i] = (short)(Math.Clamp(mix[i], -1, 1) * short.MaxValue);
        buffer.Unlock();
        buffer.CurrentLength = mix.Length * 2;
        using var sample = Mf.Sample();
        sample.AddBuffer(buffer);
        sample.SampleTime = At(from);
        sample.SampleDuration = At(from + mix.Length / 2) - At(from);
        writer.WriteSample(stream, sample);
    }

    /// <summary>Attend la fin de l'encodage et ferme le fichier.</summary>
    public void Finish() { Send(null); writer.Finalize(); }

    public void Dispose()
    {
        waiting?.Dispose();
        lock (Driver) writer.Dispose();
        foreach (var f in frames) { f.Luma.Dispose(); f.Chroma.Dispose(); f.Texture.Dispose(); }
        manager.Dispose();
    }

    /// <summary>Recopie sans réencoder dans un MP4 ordinaire : la durée annoncée devient juste. La copie est comparée à l'original.</summary>
    /// <exception cref="InvalidDataException">Copie incomplète.</exception>
    public static void Remux(string from, string to)
    {
        using (var reader = Mf.Reader(from))
        using (var writer = Mf.Writer(to, fragmented: false, hardware: false, null))
        {
            int count = Streams(reader);
            for (int s = 0; s < count; s++)
            {
                using var type = reader.GetNativeMediaType(s, 0);
                writer.SetInputMediaType(writer.AddStream(type), type, null);
            }
            writer.BeginWriting();
            foreach (var (stream, sample) in Samples(reader, count)) writer.WriteSample(stream, sample);
            writer.Finalize();
        }
        if (!Same(from, to)) throw new InvalidDataException("Copie incomplète.");
    }

    /// <summary>Mêmes pistes, avec autant d'échantillons et la même fin. Une piste encore vide au moment d'un arrêt brutal n'est pas recopiée.</summary>
    internal static bool Same(string one, string other)
    {
        static (int Count, long End)[] Filled(string path) => [.. Measure(path).Where(t => t.Count > 0)];
        var (a, b) = (Filled(one), Filled(other));
        return a.Length == b.Length && a.Zip(b).All(p => p.First.Count == p.Second.Count && Math.Abs(p.First.End - p.Second.End) <= 100_000); // 10 ms : les durées sont arrondies
    }

    /// <summary>Nombre d'images et fin de la dernière, en unités de 100 ns, sans décoder.</summary>
    public static (int Frames, long End) Length(string path) => Measure(path)[0];

    /// <summary>Par piste, l'image puis le son s'il y en a : nombre d'échantillons codés et fin du dernier.</summary>
    internal static (int Count, long End)[] Measure(string path)
    {
        using var reader = Mf.Reader(path);
        var all = new (int Count, long End)[Streams(reader)];
        foreach (var (stream, sample) in Samples(reader, all.Length)) all[stream] = (all[stream].Count + 1, Math.Max(all[stream].End, sample.SampleTime + sample.SampleDuration));
        using (var first = reader.GetNativeMediaType(0, 0))
            if (first.GetGUID(Mf.Major) != Mf.Video) Array.Reverse(all); // Windows numérote parfois le son d'abord
        return all;
    }

    static int Streams(IMFSourceReader reader)
    {
        for (int s = 0; ; s++)
            try { reader.GetNativeMediaType(s, 0).Dispose(); reader.SetStreamSelection(s, true); }
            catch (SharpGenException) { return s; } // pas d'autre piste
    }

    /// <summary>Heure d'un échantillon. Certains Windows décalent tout un fragment, jusqu'à l'image clé qu'il contient ; dans nos fichiers, chaque échantillon commence à la fin du précédent.</summary>
    /// <param name="next">Fin du précédent ; null au début de la piste.</param>
    internal static long Placed(long time, long? next) => next is { } n && Math.Abs(time - n) > 10_000 ? n : time; // 1 ms : en dessous, c'est l'arrondi

    /// <summary>Toutes les pistes, dans l'ordre du fichier.</summary>
    static IEnumerable<(int Stream, IMFSample Sample)> Samples(IMFSourceReader reader, int streams)
    {
        var next = new long?[streams];
        for (int ended = 0; ended < streams;)
        {
            using var sample = reader.ReadSample(SourceReaderIndex.AnyStream, SourceReaderControlFlag.None, out int stream, out var flags, out _);
            if (sample is not null)
            {
                sample.SampleTime = Placed(sample.SampleTime, next[stream]);
                next[stream] = sample.SampleTime + sample.SampleDuration;
                yield return (stream, sample);
            }
            if (flags.HasFlag(SourceReaderFlag.EndOfStream)) ended++;
        }
    }
}
