using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Crow.Record;
using Crow.Shell;
using Crow.Write;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using Tmds.DBus.Protocol;

namespace Crow.Capture;

/// <summary>Sous Wayland, aucun programme ne lit l'écran lui-même : il le demande au bureau, qui peut interroger l'utilisateur.</summary>
static class Portal
{
    const string Desktop = "org.freedesktop.portal.Desktop", Object = "/org/freedesktop/portal/desktop", ScreenCast = "org.freedesktop.portal.ScreenCast";

    public static bool Needed => Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 };

    /// <summary>Tous les écrans. L'utilisateur peut refuser : <see cref="OperationCanceledException"/>.</summary>
    public static async Task<BitmapSource> Shoot()
    {
        using var bus = await Connect();
        var results = await Ask(bus, "org.freedesktop.portal.Screenshot", "Screenshot", "sa{sv}", static (ref MessageWriter w) => w.WriteString(""), new() { ["interactive"] = false });
        if (!results.TryGetValue("uri", out var uri) || new Uri(uri.GetString()) is not { IsFile: true, LocalPath: var path }) throw new InvalidOperationException("Capture sans image.");
        try { return await Task.Run(() => PictureImport.Open(path, PictureImport.Whole)); }
        finally { File.Delete(path); } // le bureau l'a écrite pour CROW, souvent dans les images de l'utilisateur
    }

    static async Task<DBusConnection> Connect()
    {
        var bus = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("Aucun bus de session."));
        await bus.ConnectAsync();
        return bus;
    }

    delegate void Arguments(ref MessageWriter writer);

    static MessageBuffer Call(DBusConnection bus, string on, string at, string member, string? signature, Arguments before, Dictionary<string, VariantValue>? options)
    {
        var w = bus.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(Desktop, at, on, member, signature);
            before(ref w);
            if (options is not null) w.WriteDictionary(options);
            return w.CreateMessage();
        }
        finally { w.Dispose(); }
    }

    /// <summary>Une demande à laquelle le bureau répond plus tard, peut-être après avoir interrogé l'utilisateur.</summary>
    static async Task<Dictionary<string, VariantValue>> Ask(DBusConnection bus, string on, string member, string signature, Arguments before, Dictionary<string, VariantValue> options)
    {
        // La réponse est attendue avant la demande, à une adresse connue d'avance : elle ne peut pas passer inaperçue.
        string token = "crow" + Guid.NewGuid().ToString("N");
        string request = $"{Object}/request/{bus.UniqueName![1..].Replace('.', '_')}/{token}";
        options["handle_token"] = token;
        var answer = new TaskCompletionSource<(uint Code, Dictionary<string, VariantValue> Results)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await bus.WatchSignalAsync(Desktop, request, "org.freedesktop.portal.Request", "Response",
            static (Message m, object? _) => { var r = m.GetBodyReader(); return (r.ReadUInt32(), r.ReadDictionaryOfStringToVariantValue()); },
            (Notification<(uint, Dictionary<string, VariantValue>)> got) => { if (got.HasValue) answer.TrySetResult(got.Value); else answer.TrySetException(got.Exception!); }, ObserverFlags.None, emitOnCapturedContext: false);
        await bus.CallMethodAsync(Call(bus, on, Object, member, signature, before, options));
        var (code, results) = await answer.Task.WaitAsync(TimeSpan.FromMinutes(2));
        if (code == 1) throw new OperationCanceledException();
        return code == 0 ? results : throw new InvalidOperationException($"{member} refusé par le bureau ({code}).");
    }

    /// <summary>Vrai si chaque écran que touche la zone est partagé : un écran oublié serait noir dans l'image.</summary>
    /// <param name="zone">En pixels de l'image du bureau.</param>
    /// <param name="screens">À l'échelle des fenêtres, comme la place des images.</param>
    internal static bool Shows(PixelRect zone, IEnumerable<PixelRect> screens, IReadOnlyList<(uint Node, PixelRect? Place)> streams, double scale)
    {
        List<PixelRect> wanted = [.. screens.Select(s => Scaled(s, scale).Intersect(zone)).Where(s => !s.IsEmpty)];
        if (streams.Any(s => s.Place is null)) return streams.Count >= wanted.Count; // le bureau ne dit pas lesquels : seul leur nombre parle
        return wanted.TrueForAll(w => streams.Any(s => Scaled(s.Place!.Value, scale).Contains(w.X + w.Width / 2, w.Y + w.Height / 2))); // le milieu : un arrondi fait déborder l'écran voisin d'un pixel
    }

    static PixelRect Scaled(PixelRect p, double scale) => PixelRect.FromEdges((int)Math.Round(p.X * scale), (int)Math.Round(p.Y * scale), (int)Math.Round(p.Right * scale), (int)Math.Round(p.Bottom * scale));

    /// <summary>Écrans ou fenêtre que le bureau donne à filmer, jusqu'à ce qu'il les reprenne.</summary>
    public sealed class Cast : IDisposable
    {
        readonly DBusConnection bus;
        readonly string session;
        SafeFileHandle? file;
        volatile bool closed;

        Cast(DBusConnection bus, string session) => (this.bus, this.session) = (bus, session);

        /// <summary>Ce qui permet de reprendre les mêmes écrans la prochaine fois sans reposer la question.</summary>
        public string? Token { get; private set; }
        /// <summary>Place de chacun dans le bureau, à l'échelle des fenêtres ; null si le bureau ne la dit pas.</summary>
        public IReadOnlyList<(uint Node, PixelRect? Place)> Streams { get; private set; } = [];
        public int File => (int)file!.DangerousGetHandle();
        /// <summary>L'utilisateur a arrêté le partage depuis le bureau, ou la fenêtre n'existe plus.</summary>
        public bool Closed => closed;

        /// <param name="window">Une fenêtre, que le bureau fait choisir ; sinon, des écrans.</param>
        public static async Task<Cast> Open(bool window, bool pointer, string? token)
        {
            var bus = await Connect();
            try
            {
                var made = await Ask(bus, ScreenCast, "CreateSession", "a{sv}", static (ref MessageWriter _) => { }, new() { ["session_handle_token"] = "crow" + Guid.NewGuid().ToString("N") });
                var cast = new Cast(bus, made["session_handle"].GetString());
                await bus.WatchSignalAsync(Desktop, cast.session, "org.freedesktop.portal.Session", "Closed", static (Message _, object? _) => true, (Notification<bool> _) => cast.closed = true, ObserverFlags.None, emitOnCapturedContext: false);
                Dictionary<string, VariantValue> options = new() { ["types"] = window ? 2u : 1u, ["multiple"] = !window, ["cursor_mode"] = pointer ? 2u : 1u };
                if (!window) options["persist_mode"] = 2u; // jusqu'à ce que l'utilisateur le retire
                if (token is not null) options["restore_token"] = token;
                await Ask(bus, ScreenCast, "SelectSources", "oa{sv}", (ref MessageWriter w) => w.WriteObjectPath(cast.session), options);
                var results = await Ask(bus, ScreenCast, "Start", "osa{sv}", (ref MessageWriter w) => { w.WriteObjectPath(cast.session); w.WriteString(""); }, []);
                cast.Token = results.TryGetValue("restore_token", out var again) ? again.GetString() : null;
                var streams = results["streams"];
                cast.Streams = [.. Enumerable.Range(0, streams.Count).Select(i => streams.GetItem(i)).Select(s => (s.GetItem(0).GetUInt32(), PlaceOf(s.GetItem(1).GetDictionary<string, VariantValue>())))];
                if (cast.Streams.Count == 0) throw new InvalidOperationException("Rien à filmer.");
                cast.file = await bus.CallMethodAsync(Call(bus, ScreenCast, Object, "OpenPipeWireRemote", "oa{sv}", (ref MessageWriter w) => w.WriteObjectPath(cast.session), []), static (Message m, object? _) => m.GetBodyReader().ReadHandle<SafeFileHandle>());
                return cast;
            }
            catch { bus.Dispose(); throw; }

            static PixelRect? PlaceOf(Dictionary<string, VariantValue> about) =>
                about.TryGetValue("position", out var p) && about.TryGetValue("size", out var s) ? new(p.GetItem(0).GetInt32(), p.GetItem(1).GetInt32(), s.GetItem(0).GetInt32(), s.GetItem(1).GetInt32()) : null;
        }

        public void Dispose()
        {
            file?.Dispose();
            bus.Dispose(); // le bureau ferme la session avec la connexion
        }
    }

    /// <summary>Les images d'un <see cref="Cast"/>. Le bureau n'en envoie que lorsque l'écran change : la dernière reste.</summary>
    public sealed class Film : IScene
    {
        readonly Cast cast;
        readonly PixelRect? zone;
        readonly double scale;
        readonly Chain chain;
        readonly SKBitmap?[] last;
        PixelRect inside; // la fenêtre, dans son image

        /// <param name="zone">En pixels de l'image du bureau ; null : toute la fenêtre choisie.</param>
        /// <param name="scale">Pixels de cette image par pixel où se placent les fenêtres.</param>
        public Film(Cast cast, PixelRect? zone, double scale)
        {
            (this.cast, this.zone, this.scale, last) = (cast, zone, scale, new SKBitmap?[cast.Streams.Count]);
            chain = new Chain(string.Join('\n', cast.Streams.Select((s, i) => $"pipewiresrc fd={cast.File} path={s.Node} do-timestamp=true ! videoconvert ! video/x-raw,format={{BGRx,BGRA}} ! appsink name=out{i} sync=false max-buffers=1 drop=true"))).Play();
            var patience = Stopwatch.StartNew();
            while (!Ready)
            {
                Take(20);
                if (Gone || patience.ElapsedMilliseconds > 8000) { Dispose(); throw new TimeoutException("Le bureau n'envoie pas d'image."); }
            }
        }

        public PixelRect Content => zone is { } z && Screens().Any(s => !s.Intersect(z).IsEmpty) ? z : zone is null ? inside with { X = 0, Y = 0 } : Screens().Aggregate((a, b) => a.Union(b));
        public double Scale => scale;
        public bool Ready => Array.TrueForAll(last, b => b is not null);
        public bool Gone { get; private set; }

        /// <summary>Place de chaque image. Sans position, un écran seul est celui de la zone.</summary>
        IEnumerable<PixelRect> Screens() => cast.Streams.Select((s, i) => s.Place is { } p && zone is not null
            ? Scaled(p, scale)
            : new(0, 0, last[i]!.Width, last[i]!.Height));

        void Take(int wait)
        {
            try
            {
                chain.Check();
                for (int i = 0; i < last.Length; i++)
                {
                    using var sample = chain.Pull("out" + i, wait);
                    if (sample is null) { Gone |= chain.IsDone("out" + i); continue; }
                    var (width, height) = sample.Picture;
                    if (width == 0) continue; // GNOME envoie parfois un bloc vide
                    if (last[i] is not { } held || (held.Width, held.Height) != (width, height)) { last[i]?.Dispose(); last[i] = held = new(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque)); }
                    sample.CopyPicture(held.GetPixelSpan());
                    if (zone is null) inside = Solid(MemoryMarshal.Cast<byte, uint>(held.GetPixelSpan()), width, height);
                }
            }
            catch (InvalidDataException e) { Log.Info($"Le bureau n'envoie plus d'image : {e.GetType().Name}"); Gone = true; }
            Gone |= cast.Closed;
        }

        /// <summary>GNOME donne une fenêtre dans un coin d'une image de la taille de l'écran, vide autour : seule la transparence dit où elle est. Son ombre n'en fait pas partie.</summary>
        internal static PixelRect Solid(ReadOnlySpan<uint> pixels, int width, int height)
        {
            var (left, top, right, bottom) = (width, height, 0, 0);
            for (int y = 0; y < height; y++)
            {
                var line = pixels.Slice(y * width, width);
                int last = line.LastIndexOfAnyInRange(0x80000000u, uint.MaxValue);
                if (last < 0) continue;
                (left, right) = (Math.Min(left, line.IndexOfAnyInRange(0x80000000u, uint.MaxValue)), Math.Max(right, last + 1));
                (top, bottom) = (Math.Min(top, y), y + 1);
            }
            return right == 0 ? new(0, 0, width, height) : PixelRect.FromEdges(left, top, right, bottom); // image sans transparence
        }

        public void Draw(SKCanvas canvas, SKSamplingOptions smooth)
        {
            var (content, from) = (Content, inside); // avant les nouvelles images : la taille donnée pour celle-ci
            Take(0);
            if (zone is null)
            {
                using var whole = SKImage.FromPixels(last[0]!.PeekPixels());
                var part = SKRect.Create(from.X, from.Y, from.Width, from.Height);
                canvas.DrawImage(whole, part, SKRect.Create(from.Width, from.Height), smooth);
                return;
            }
            foreach (var (at, picture) in Screens().Zip(last))
            {
                using var image = SKImage.FromPixels(picture!.PeekPixels());
                var to = SKRect.Create(at.X - content.X, at.Y - content.Y, at.Width, at.Height);
                canvas.DrawImage(image, to, (at.Width, at.Height) == (picture.Width, picture.Height) ? smooth : Recorder.Smooth);
            }
        }

        public (bool Inside, bool Typing) Aims(int x, int y) => default; // le bureau ne dit ni où est la souris, ni ce que l'on tape

        public void Dispose()
        {
            chain.Dispose();
            foreach (var b in last) b?.Dispose();
        }
    }
}
