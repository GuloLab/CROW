namespace Crow.Record;

partial record VideoInfo
{
    /// <exception cref="Exception">Fichier illisible, ou sans image.</exception>
    public static VideoInfo Read(string path)
    {
        var video = VideoFile.Times(path, "video_0");
        if (video.Count == 0) throw new InvalidDataException("Vidéo sans image.");
        using var chain = new Chain("filesrc name=file ! qtdemux name=d d.video_0 ! appsink name=out sync=false max-buffers=1").Set("file", "location", path).Play();
        using var first = chain.All("out").First();
        // L'écart le plus courant entre deux images : une image perdue l'allonge, sans changer la cadence.
        long[] times = [.. video.Select(t => t.At).Order()], steps = [.. times.Zip(times.Skip(1), (a, b) => b - a).Where(d => d > 0).Order()];
        int fps = steps.Length == 0 ? 30 : Math.Clamp((int)Math.Round(1e9 / steps[steps.Length / 2]), 1, 240);
        int frames = (int)Math.Round(video.Max(t => t.At + t.Long) * (double)fps / 1e9);
        return new(path, first["width"], first["height"], fps, frames, VideoFile.Times(path, "audio_0").Count > 0);
    }
}

/// <summary>Écrit la vidéo découpée dans un nouveau fichier, en MP4 (REC-08) ou en GIF (REC-09). L'original n'est que lu.</summary>
static partial class VideoExport
{
    /// <summary>Réencodée : une vidéo ne peut être coupée telle quelle que toutes les deux secondes.</summary>
    /// <param name="progress">De 0 à 1.</param>
    public static void ToMp4(VideoInfo video, VideoCut cut, string path, VideoQuality quality, Action<double> progress, CancellationToken stop, bool hardware = true) => Write(path, temporary =>
    {
        int width = video.Width & ~1, height = video.Height & ~1;
        using var source = new Source(video, "I420", width, height);
        using var file = VideoFile.Open(temporary, width, height, video.Fps, quality, hardware, video.HasSound, fragmented: false, format: "I420");
        using var sound = video.HasSound ? Sound(video, cut).GetEnumerator() : null;
        long heard = 0;
        void Hear(long until)
        {
            while (heard < until && sound?.MoveNext() == true) { file.WriteSound(sound.Current, heard); heard += sound.Current.Length / 2; }
        }
        byte[] pixels = [];
        foreach (var (picture, at) in source.Pictures(cut))
        {
            stop.ThrowIfCancellationRequested();
            while (!file.Takes()) Thread.Sleep(1); // l'encodeur rattrape son retard
            if (pixels.Length != picture.Length) pixels = new byte[picture.Length];
            picture.CopyTo(pixels.AsSpan());
            file.Write(pixels, at.From, at.Count);
            Hear((long)at.To * SoundTrack.Rate / video.Fps);
            progress((double)at.To / cut.KeptFrames);
        }
        Hear(long.MaxValue);
        file.Finish();
    });

    public static void ToGif(VideoInfo video, VideoCut cut, string path, GifSize size, Action<double> progress, CancellationToken stop) => Write(path, temporary =>
    {
        var (most, fps) = Of(size);
        int width = Math.Min(most, video.Width & ~1), height = Math.Max(1, (int)Math.Round((double)(video.Height & ~1) * width / (video.Width & ~1)));
        using var source = new Source(video, "BGRx", width, height);
        using var output = File.Create(temporary);
        var gif = new GifWriter(output, width, height);
        var pixels = new uint[width * height];
        int next = 0; // rang de la prochaine image du GIF
        foreach (var (picture, at) in source.Pictures(cut))
        {
            stop.ThrowIfCancellationRequested();
            if ((long)next * video.Fps / fps >= at.To) continue;
            picture.CopyTo(pixels.AsSpan());
            for (int i = 0; i < pixels.Length; i++) pixels[i] |= 0xFF000000;
            gif.Add(pixels, next * 100 / fps);
            while ((long)next * video.Fps / fps < at.To) next++;
            progress((double)at.To / cut.KeptFrames);
        }
        gif.Finish((int)(cut.KeptFrames * 100L / video.Fps));
    });

    static IEnumerable<float[]> Sound(VideoInfo video, VideoCut cut)
    {
        using var chain = new Chain($"filesrc name=file ! qtdemux name=d d.audio_0 ! queue ! decodebin ! audioconvert ! audioresample ! audio/x-raw,format=F32LE,layout=interleaved,rate={SoundTrack.Rate},channels=2 ! appsink name=out sync=false max-buffers=20").Set("file", "location", video.Path);
        Prepare(chain);
        foreach (var piece in Sound(video, cut, Read)) yield return piece;

        IEnumerable<(long, float[])> Read(long from)
        {
            chain.Seek(from * 1_000_000_000 / SoundTrack.Rate);
            foreach (var sample in chain.All("out"))
                using (sample)
                {
                    var data = new float[sample.Length / 4];
                    sample.CopyTo(data.AsSpan());
                    yield return ((long)Math.Round(sample.Time * (double)SoundTrack.Rate / 1e9), data);
                }
        }
    }

    static void Prepare(Chain chain)
    {
        chain.Play();
        if (!chain.Ready(10_000)) { chain.Check(); throw new InvalidDataException("Vidéo illisible."); }
    }

    /// <summary>Images de l'original, décodées, dans ce format et à cette taille.</summary>
    sealed class Source : IDisposable
    {
        readonly Chain chain;
        readonly VideoInfo video;

        public Source(VideoInfo video, string format, int width, int height)
        {
            this.video = video;
            chain = new Chain($"filesrc name=file ! qtdemux name=d d.video_0 ! queue ! decodebin ! videoconvert ! videoscale method=lanczos add-borders=false ! video/x-raw,format={format},width={width},height={height},pixel-aspect-ratio=1/1{(format == "I420" ? ",colorimetry=bt709" : "")} ! appsink name=out sync=false max-buffers=4").Set("file", "location", video.Path);
            try { Prepare(chain); } catch { chain.Dispose(); throw; }
        }

        /// <summary>Images gardées et les rangs qu'elles couvrent dans la vidéo découpée. Une image n'est valable que jusqu'à la suivante.</summary>
        public IEnumerable<(Sample Picture, FrameRange At)> Pictures(VideoCut cut)
        {
            int before = 0; // images gardées avant ce passage
            foreach (var range in cut.Kept)
            {
                chain.Seek(video.TimeOf(range.From).Ticks * 100);
                Sample? held = null;
                int since = 0;
                try
                {
                    // Une image dure jusqu'à la suivante : on ne l'écrit donc qu'en la connaissant.
                    foreach (var next in chain.All("out").Select(s => (Sample?)s).Append(null))
                    {
                        int rank = next is null ? range.To : (int)Math.Round(next.Time * (double)video.Fps / 1e9);
                        if (held is not null && Math.Max(since, range.From) is var from && Math.Min(rank, range.To) is var to && from < to) yield return (held, new(before + from - range.From, before + to - range.From));
                        held?.Dispose();
                        (held, since) = (next, rank);
                        if (rank >= range.To) break;
                    }
                }
                finally { held?.Dispose(); }
                before += range.Count;
            }
        }

        public void Dispose() => chain.Dispose();
    }
}
