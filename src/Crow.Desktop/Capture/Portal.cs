using System.Windows.Media.Imaging;
using Crow.Write;
using Tmds.DBus.Protocol;

namespace Crow.Capture;

/// <summary>Sous Wayland, aucun programme ne lit l'écran lui-même : il le demande au bureau, qui peut interroger l'utilisateur.</summary>
static class Portal
{
    public static bool Needed => Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 };

    /// <summary>Tous les écrans. L'utilisateur peut refuser : <see cref="OperationCanceledException"/>.</summary>
    public static async Task<BitmapSource> Shoot()
    {
        const string Desktop = "org.freedesktop.portal.Desktop";
        using var bus = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("Aucun bus de session."));
        await bus.ConnectAsync();
        // La réponse est attendue avant la demande, à une adresse connue d'avance : elle ne peut pas passer inaperçue.
        string token = "crow" + Guid.NewGuid().ToString("N");
        string request = $"/org/freedesktop/portal/desktop/request/{bus.UniqueName![1..].Replace('.', '_')}/{token}";
        var answer = new TaskCompletionSource<(uint Code, Dictionary<string, VariantValue> Results)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await bus.WatchSignalAsync(Desktop, request, "org.freedesktop.portal.Request", "Response",
            static (Message m, object? _) => { var r = m.GetBodyReader(); return (r.ReadUInt32(), r.ReadDictionaryOfStringToVariantValue()); },
            (Notification<(uint, Dictionary<string, VariantValue>)> got) => { if (got.HasValue) answer.TrySetResult(got.Value); else answer.TrySetException(got.Exception!); }, ObserverFlags.None, emitOnCapturedContext: false);
        await bus.CallMethodAsync(Ask());
        var (code, results) = await answer.Task.WaitAsync(TimeSpan.FromMinutes(2));
        if (code == 1) throw new OperationCanceledException();
        if (code != 0 || !results.TryGetValue("uri", out var uri) || new Uri(uri.GetString()) is not { IsFile: true, LocalPath: var path }) throw new InvalidOperationException($"Capture refusée par le bureau ({code}).");
        try { return await Task.Run(() => PictureImport.Open(path, PictureImport.Whole)); }
        finally { File.Delete(path); } // le bureau l'a écrite pour CROW, souvent dans les images de l'utilisateur

        MessageBuffer Ask()
        {
            using var w = bus.GetMessageWriter();
            w.WriteMethodCallHeader(Desktop, "/org/freedesktop/portal/desktop", "org.freedesktop.portal.Screenshot", "Screenshot", "sa{sv}");
            w.WriteString("");
            w.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = token, ["interactive"] = false });
            return w.CreateMessage();
        }
    }
}
