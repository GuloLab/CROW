using System.Diagnostics;
using Crow.Shell;
using Tmds.DBus.Protocol;

namespace Crow.Capture;

/// <summary>Éléments d'interface des autres applications, d'après le service d'accessibilité du bureau (AT-SPI) : places et noms y sont seulement lus. Certaines applications ne le servent pas.</summary>
static class Accessible
{
    const string Item = "org.a11y.atspi.Accessible", Placed = "org.a11y.atspi.Component";
    const int MaxName = 80; // au-delà, c'est le contenu d'un document et non le nom d'un bouton
    static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(400);
    static readonly uint[] MenuItems = [8, 33, 35, 45]; // à cocher, sous-menu, simple, à choisir
    static readonly uint[] Unnamed = [16, 23, 39, 40, 69]; // dialogue, cadre, panneau, mot de passe, fenêtre : leur nom ne dit pas où cliquer
    const int Showing = 25;

    readonly record struct Node(string Bus, string Path) { public bool IsNone => Path.EndsWith("/null", StringComparison.Ordinal); }

    static DBusConnection? shared;

    /// <summary>Son propre bus, dont le bureau donne l'adresse. Gardé : la recherche suit la souris.</summary>
    static async Task<DBusConnection> Connect()
    {
        if (shared is { } open) return open;
        using var session = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("Aucun bus de session."));
        await session.ConnectAsync();
        string address = await Ask(session, new("org.a11y.Bus", "/org/a11y/bus"), "org.a11y.Bus", "GetAddress", static r => r.ReadString());
        var bus = new DBusConnection(address);
        await bus.ConnectAsync();
        return shared = bus;
    }

    delegate T Answer<T>(Reader reader);

    static Task<T> Ask<T>(DBusConnection bus, Node to, string on, string member, Answer<T> read, params object[] given)
    {
        var w = bus.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(to.Bus, to.Path, on, member, string.Concat(given.Select(g => g switch { int => "i", uint => "u", _ => "s" })));
            foreach (object g in given) if (g is int i) w.WriteInt32(i); else if (g is uint u) w.WriteUInt32(u); else w.WriteString((string)g);
            return bus.CallMethodAsync(w.CreateMessage(), static (Message m, object? how) => ((Answer<T>)how!)(m.GetBodyReader()), read);
        }
        finally { w.Dispose(); }
    }

    static Node ReadNode(ref Reader r) { r.AlignStruct(); return new(r.ReadString(), r.ReadObjectPathAsString()); }

    static async Task<Node[]> Children(DBusConnection bus, Node of)
    {
        try
        {
            return await Ask(bus, of, Item, "GetChildren", static r =>
            {
                var all = new List<Node>();
                var end = r.ReadArrayStart(DBusType.Struct);
                while (r.HasNext(end)) all.Add(ReadNode(ref r));
                return all.Where(n => !n.IsNone).ToArray();
            });
        }
        catch (DBusErrorReplyException) { return []; } // disparu entre-temps
    }

    static async Task<PixelRect> PlaceOf(DBusConnection bus, Node of)
    {
        try { return await Ask(bus, of, Placed, "GetExtents", static r => { r.AlignStruct(); return new PixelRect(r.ReadInt32(), r.ReadInt32(), Math.Max(0, r.ReadInt32()), Math.Max(0, r.ReadInt32())); }, 0u); }
        catch (DBusErrorReplyException) { return default; } // sans place, comme une application
    }

    static Task<uint> RoleOf(DBusConnection bus, Node of) => Ask(bus, of, Item, "GetRole", static r => r.ReadUInt32());

    static async Task<string?> NameOf(DBusConnection bus, Node of, uint role)
    {
        if (Unnamed.Contains(role)) return null;
        string name = await Ask(bus, of, "org.freedesktop.DBus.Properties", "Get", static r => r.ReadVariantValue().GetString(), Item, "Name");
        name = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return name.Length is 0 or > MaxName ? null : name;
    }

    /// <summary>Ce que cette application montre à cet endroit ; null si elle n'en dit rien à temps.</summary>
    /// <param name="window">Sa fenêtre à cet endroit.</param>
    /// <param name="menu">C'est un menu : ces applications ne le trouvent pas par sa place.</param>
    public static async Task<(PixelRect Place, string? Name)?> At((int X, int Y) at, int process, PixelRect window, bool menu)
    {
        if (process == 0) return null;
        try { return await Task.Run(() => Find(at, process, window, menu)).WaitAsync(Limit); }
        catch (Exception e) when (e is TimeoutException or DBusExceptionBase or InvalidOperationException or IOException) { if (shared is not null && e is not (TimeoutException or DBusErrorReplyException)) shared = null; return null; }
    }

    static async Task<(PixelRect, string?)?> Find((int X, int Y) at, int process, PixelRect window, bool menu)
    {
        var watch = Stopwatch.StartNew();
        var bus = await Connect();
        var owned = new List<Node>();
        foreach (var app in await Children(bus, new("org.a11y.atspi.Registry", "/org/a11y/atspi/accessible/root")))
            try { if (await Ask(bus, new("org.freedesktop.DBus", "/org/freedesktop/DBus"), "org.freedesktop.DBus", "GetConnectionUnixProcessID", static r => r.ReadUInt32(), app.Bus) == process) owned.AddRange(await Children(bus, app)); }
            catch (DBusErrorReplyException) { } // fermée entre-temps
        if (menu)
        {
            for (var level = owned; level.Count > 0 && watch.Elapsed < Limit;)
            {
                level = [.. (await Task.WhenAll(level.Take(300).Select(n => Children(bus, n)))).SelectMany(c => c)];
                var places = await Task.WhenAll(level.Select(n => PlaceOf(bus, n)));
                foreach (var (node, place) in level.Zip(places))
                    if (place.Contains(at.X, at.Y) && await RoleOf(bus, node) is var kind && MenuItems.Contains(kind) && await Ask(bus, node, Item, "GetState", static r => { r.ReadArrayStart(DBusType.UInt32); return (r.ReadUInt32() >> Showing & 1) != 0; })) return (place, await NameOf(bus, node, kind));
            }
            return null;
        }
        // Parmi plusieurs fenêtres de la même application, celle qui a cette place.
        var frames = await Task.WhenAll(owned.Select(async n => (Node: n, Place: await PlaceOf(bus, n))));
        if (frames.Where(f => f.Place.Contains(at.X, at.Y)).OrderBy(f => Math.Abs(f.Place.X - window.X) + Math.Abs(f.Place.Y - window.Y) + Math.Abs(f.Place.Width - window.Width) + Math.Abs(f.Place.Height - window.Height)).FirstOrDefault() is not { Node.Bus: not null } found) return null;
        for (int depth = 0; depth < 50 && watch.Elapsed < Limit; depth++)
        {
            Node inner;
            try { inner = await Ask(bus, found.Node, Placed, "GetAccessibleAtPoint", static r => ReadNode(ref r), at.X, at.Y, 0u); }
            catch (DBusErrorReplyException) { break; }
            if (inner.IsNone || inner == found.Node) break;
            found = (inner, await PlaceOf(bus, inner) is { Width: >= 4, Height: >= 4 } place ? place : found.Place);
        }
        return (found.Place, await NameOf(bus, found.Node, await RoleOf(bus, found.Node)));
    }

    /// <summary>Recherche, pour le sélecteur, dans les fenêtres du bureau figé.</summary>
    /// <param name="windows">De la plus haute à la plus basse, avec leur programme.</param>
    public static Func<(int X, int Y), Task<PixelRect?>> Around(IReadOnlyList<(PixelRect Place, int Process)> windows) => async at =>
        windows.FirstOrDefault(w => w.Place.Contains(at.X, at.Y)) is { Process: > 0 } w && await At(at, w.Process, w.Place, menu: false) is var (place, _) && place.Intersect(w.Place) is { IsEmpty: false } seen ? seen : null;
}
