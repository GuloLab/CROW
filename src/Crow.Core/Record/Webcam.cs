namespace Crow.Record;

// Ce que Linux en donne, par Video4Linux.
partial class Webcam
{
    /// <summary>Sans en allumer aucune.</summary>
    public static Task<IReadOnlyList<(string Id, string Name)>> All() => Task.Run<IReadOnlyList<(string, string)>>(() =>
    {
        const string Folder = "/sys/class/video4linux";
        if (!Directory.Exists(Folder)) return [];
        static string Read(string device, string what) { try { return File.ReadAllText(Path.Combine(device, what)).Trim(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; } }
        return [.. Directory.GetDirectories(Folder).Where(d => Read(d, "index") == "0").Order().Select(d => ("/dev/" + Path.GetFileName(d), Read(d, "name")))]; // les autres index ne donnent pas d'image
    });

    /// <summary>D'où vient l'image ; les essais donnent une mire.</summary>
    internal static Func<string?, Chain>? Source { get; set; }

    static Chain Open(string device) => new Chain("v4l2src name=camera ! video/x-raw,width=[320,1280],framerate=[15/1,60/1];image/jpeg,width=[320,1280],framerate=[15/1,60/1] ! decodebin ! videoconvert ! video/x-raw,format=BGRx ! appsink name=out sync=false max-buffers=1 drop=true").Set("camera", "device", device);

    /// <summary>Jusqu'à la fermeture. Lève si l'appareil manque ou ne répond plus.</summary>
    async Task Film(string? id)
    {
        var all = Source is null ? await All() : [];
        if (Source is null && all.Count == 0) throw new IOException("Aucune webcam.");
        using var chain = Source?.Invoke(id) ?? Open(all.FirstOrDefault(d => d.Id == id, all[0]).Id);
        chain.Play();
        last = Environment.TickCount64;
        while (!stop.IsCancellationRequested)
        {
            using var sample = chain.Pull("out", 100);
            if (sample is not null) { Put(sample["width"], sample["height"], to => sample.CopyTo(to.AsSpan())); missing = false; continue; }
            chain.Check();
            if (Environment.TickCount64 - last > Frozen) throw new TimeoutException("Webcam sans image.");
        }
    }
}
