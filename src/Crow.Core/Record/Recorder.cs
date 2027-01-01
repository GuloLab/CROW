using System.Diagnostics;
using System.Runtime.InteropServices;
using Crow.Capture;
using Crow.Shell;
using SkiaSharp;

namespace Crow.Record;

/// <summary>Ce qui est filmé : des écrans ou une fenêtre.</summary>
interface IScene : IDisposable
{
    /// <summary>Place sur le bureau, en pixels ; change avec la fenêtre filmée.</summary>
    PixelRect Content { get; }
    /// <summary>Échelle de l'écran, pour la taille des marques.</summary>
    double Scale { get; }
    /// <summary>Une image est arrivée.</summary>
    bool Ready { get; }
    /// <summary>Fenêtre fermée, ou écran débranché : il n'y a plus rien à filmer.</summary>
    bool Gone { get; }
    /// <summary>Dessine l'image de cet instant, le coin de <see cref="Content"/> en 0, 0.</summary>
    void Draw(SKCanvas canvas, SKSamplingOptions smooth);
    /// <summary>Inside : ce point montre ce qui est filmé, et non une fenêtre qui le recouvre, ni la barre de CROW. Typing : le clavier y va.</summary>
    (bool Inside, bool Typing) Aims(int x, int y);
}

/// <summary>Filme dans un MP4, à cadence constante. Les images sont composées par le processeur : une copie de l'écran, puis la webcam et les marques.</summary>
sealed partial class Recorder
{
    readonly Func<IScene> open;

    /// <param name="open">Ouvre ce qui est filmé, sur le fil de la vidéo.</param>
    /// <param name="path">Fichier .mp4 final. Pendant l'enregistrement, la vidéo est à côté, en .part.mp4.</param>
    /// <param name="hardware">Chercher d'abord l'encodeur de la carte graphique.</param>
    /// <param name="marks">Clics et raccourcis à dessiner dans la vidéo.</param>
    /// <param name="camera">Webcam à incruster. Fermée dès la dernière image : la copie finale peut être longue.</param>
    /// <param name="inputs">Sons à mélanger sur une seule piste ; vide pour une vidéo muette.</param>
    public Recorder(Func<IScene> open, string path, int fps, VideoQuality quality, bool hardware = true, InputMarks? marks = null, Webcam? camera = null, WebcamLook? look = null, params SoundInput[] inputs)
    {
        (this.open, this.path, this.fps, this.quality, this.hardware, this.marks, this.inputs, this.camera, this.look) = (open, path, fps, quality, hardware, marks, inputs, camera, look ?? new());
        new Thread(Run) { Name = "Vidéo", IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
    }

    (long Frames, long Dropped, bool Hardware, bool Finished) Film(string part)
    {
        VideoFile? file = null;
        // D'abord : un micro met parfois une demi-seconde à s'ouvrir.
        Volatile.Write(ref sounds, [.. inputs.Select(i => new SoundSource(i, clock.At))]);
        try
        {
            using var scene = open();
            var patience = Stopwatch.StartNew();
            while (!(scene.Ready && Array.TrueForAll(sounds, s => s.Ready)) && patience.Elapsed < FirstImages && !stop.IsSet) Thread.Sleep(2);

            var content = scene.Content;
            var (width, height) = SizeOf(content.Width, content.Height, fps);
            file = VideoFile.Open(part, width, height, fps, quality, hardware, inputs.Length > 0);
            Hardware = file.Hardware;
            using var frame = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using var canvas = new SKCanvas(frame);
            using var layer = camera is null ? null : new WebcamLayer(camera, look);
            using var painter = marks is null ? null : new MarkPainter(Keep, width, height, scene.Scale * Reduction(content, width, height));

            clock.Start(RecordClock.Now);
            var (frames, dropped) = (0L, 0L);
            try
            {
                long n = 0;
                for (bool resumed = true; ; n++)
                {
                    do
                    {
                        while (IsPaused && !stop.IsSet && !scene.Gone) { resumed = true; stop.Wait(10); }
                        long left = n * TimeSpan.TicksPerSecond / fps - Elapsed.Ticks;
                        if (left > 0) Thread.Sleep((int)Math.Ceiling(left / (double)TimeSpan.TicksPerMillisecond)); // Linux se réveille à 0,1 ms près
                    }
                    while (IsPaused && !stop.IsSet && !scene.Gone); // pause demandée pendant l'attente
                    if (n > 0 && (stop.IsSet || scene.Gone)) break;
                    WriteSound(file, (long)((Elapsed - SoundDelay).TotalSeconds * SoundTrack.Rate));
                    if (!file.Takes() || (Elapsed.TotalSeconds * fps - n) > Late) { dropped++; continue; }
                    content = scene.Content;
                    var whole = PlaceIn(content, content, width, height);
                    float scale = whole.Width / content.Width;
                    canvas.Clear(SKColors.Black);
                    canvas.Save();
                    canvas.ClipRect(Box(whole));
                    canvas.Translate(whole.X, whole.Y);
                    canvas.Scale(scale);
                    scene.Draw(canvas, scale == 1 ? SKSamplingOptions.Default : Smooth);
                    canvas.Restore();
                    layer?.Draw(canvas, PlaceIn(content, look.PlaceIn(content), width, height));
                    if (painter is not null) Mark(canvas, painter, scene, TimeSpan.FromSeconds((double)n / fps), content, whole, scale, resumed);
                    canvas.Flush();
                    resumed = false;
                    file.Write(frame.GetPixelSpan(), n);
                    frames++;
                }
                long end = n * SoundTrack.Rate / fps; // le son finit avec l'image
                if (sounds.Length > 0) Thread.Sleep(SoundDelay);
                WriteSound(file, end);
            }
            catch (Exception e) when (frames > 0) { Log.Error("Vidéo interrompue, gardée jusque-là", e); Cut(e); } // disque plein
            bool finished = false;
            try { file.Finish(); finished = true; }
            catch (Exception e) when (frames > 0) { Log.Error("Fin de la vidéo", e); Cut(e); } // un MP4 fragmenté reste lisible
            return (frames, dropped, file.Hardware, finished);
        }
        finally
        {
            foreach (var s in sounds) s.Dispose();
            file?.Dispose();
        }
    }

    const int Late = 4; // images de retard rattrapées ; au-delà, la composition est trop lente pour cette taille, et la vidéo irait plus vite que la réalité
    internal static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);
    internal static SKRect Box(Viewport v) => new(v.X, v.Y, v.X + v.Width, v.Y + v.Height);
    static SKImage Keep(uint[] pixels, int width, int height) => SKImage.FromPixelCopy(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), MemoryMarshal.AsBytes(pixels.AsSpan()));

    /// <summary>Marques de cette image. Une fenêtre filmée ne montre que ce qui lui est destiné : ni clic sur ce qui la recouvre, ni raccourci tapé ailleurs.</summary>
    void Mark(SKCanvas canvas, MarkPainter painter, IScene scene, TimeSpan at, PixelRect content, Viewport whole, double scale, bool resumed)
    {
        var (x, y) = marks!.Follow(RecordClock.Now);
        var (inside, typing) = scene.Aims(x, y);
        (double X, double Y)? pointer = inside ? (x - content.X, y - content.Y) : null;
        marks.Read(at, pointer, typing, resumed);
        foreach (var (image, place, opacity) in painter.Draw(marks, at, pointer, whole, scale))
        {
            using var paint = new SKPaint { Color = SKColors.Black.WithAlpha((byte)Math.Round(255 * opacity)) };
            canvas.DrawImage(image, Box(place), Smooth, paint);
        }
    }
}

/// <summary>Webcam dans l'image de la vidéo, dans sa forme et bordée de clair.</summary>
sealed class WebcamLayer(Webcam camera, WebcamLook look) : IDisposable
{
    SKImage? image;
    int seen;

    public void Draw(SKCanvas canvas, Viewport place)
    {
        camera.Read(ref seen, (pixels, w, h) =>
        {
            image?.Dispose();
            image = w == 0 ? null : SKImage.FromPixelCopy(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), pixels);
        });
        if (image is null) return;
        var (keptX, keptY) = look.Kept(image.Width, image.Height);
        float w = (float)(image.Width * keptX), h = (float)(image.Height * keptY), radius = (float)(look.Radius * place.Height), edge = 0.014f * place.Height;
        var box = Recorder.Box(place);
        canvas.Save();
        using (var shape = new SKRoundRect(box, radius)) canvas.ClipRoundRect(shape, antialias: true);
        canvas.DrawImage(image, SKRect.Create((image.Width - w) / 2, (image.Height - h) / 2, w, h), box, Recorder.Smooth);
        using var line = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 2 * edge, Color = new(0xF6, 0xF7, 0xF9), IsAntialias = true }; // la moitié du dehors est coupée
        canvas.DrawRoundRect(box, radius, radius, line);
        canvas.Restore();
    }

    public void Dispose() => image?.Dispose();
}

/// <summary>Place d'une image dans la vidéo, comme celle de Windows.</summary>
readonly record struct Viewport(float X, float Y, float Width, float Height);
