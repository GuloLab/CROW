# Faux bureau D-Bus : lecteur d'icônes, notifications, veille, et au choix le portail. Écrit ce qu'il reçoit ; « menu <texte> » et « clic » sur l'entrée standard agissent sur l'icône.
import os, socket, subprocess, sys, threading, dbus, dbus.lowlevel, dbus.service, dbus.mainloop.glib
from gi.repository import GLib
dbus.mainloop.glib.DBusGMainLoop(set_as_default=True)
bus = dbus.SessionBus()
def dit(*a): print(*a, flush=True)
items = []
W = "org.kde.StatusNotifierWatcher"
class Watcher(dbus.service.Object):
    @dbus.service.method(W, in_signature="s", sender_keyword="sender")
    def RegisterStatusNotifierItem(self, name, sender=None):
        items.append((sender, name if name.startswith("/") else "/StatusNotifierItem")); dit("icone", name.split("-")[0])
    @dbus.service.method("org.freedesktop.DBus.Properties", in_signature="ss", out_signature="v")
    def Get(self, i, p): return {"IsStatusNotifierHostRegistered": True, "ProtocolVersion": 0}.get(p, dbus.Array([], signature="s"))
    @dbus.service.method("org.freedesktop.DBus.Properties", in_signature="s", out_signature="a{sv}")
    def GetAll(self, i): return {"IsStatusNotifierHostRegistered": True}
class Notes(dbus.service.Object):
    n = 0
    @dbus.service.method("org.freedesktop.Notifications", in_signature="susssasa{sv}i", out_signature="u")
    def Notify(self, app, old, icon, title, body, actions, hints, time):
        self.n += 1; dit("notification", repr(str(title)), repr(str(body)), list(map(str, actions))); n = self.n
        if actions and "ouvre" in sys.argv: GLib.timeout_add(300, lambda: self.ActionInvoked(n, actions[0]))
        return n
    @dbus.service.method("org.freedesktop.Notifications", out_signature="as")
    def GetCapabilities(self): return ["actions", "body"]
    @dbus.service.signal("org.freedesktop.Notifications", signature="us")
    def ActionInvoked(self, n, a): pass
class Veille(dbus.service.Object):
    @dbus.service.method("org.freedesktop.ScreenSaver", in_signature="ss", out_signature="u", sender_keyword="sender")
    def Inhibit(self, app, why, sender=None):
        dit("veille retenue", app, why); bus.watch_name_owner(sender, lambda o: None if o else dit("veille rendue")); return 1
class Files(dbus.service.Object):
    @dbus.service.method("org.freedesktop.FileManager1", in_signature="ass")
    def ShowItems(self, uris, _): dit("montre", [str(u).rsplit("/", 1)[1] for u in uris])
class Portail(dbus.service.Object):
    refuse = False
    def repond(self, sender, options, code, results):
        where = "/org/freedesktop/portal/desktop/request/" + sender[1:].replace(".", "_") + "/" + str(options["handle_token"])
        def envoie():
            m = dbus.lowlevel.SignalMessage(where, "org.freedesktop.portal.Request", "Response"); m.append(dbus.UInt32(code), dbus.Dictionary(results, signature="sv"), signature="ua{sv}"); bus.send_message(m)
        GLib.timeout_add(200, envoie); return dbus.ObjectPath(where)
    @dbus.service.method("org.freedesktop.portal.Screenshot", in_signature="sa{sv}", out_signature="o", sender_keyword="sender")
    def Screenshot(self, parent, options, sender=None):
        dit("portail image", "refusée" if Portail.refuse else "")
        if Portail.refuse: return self.repond(sender, options, 1, {})
        path = os.environ["PILOTE"] + "/Écran 1.png"; subprocess.run(["import", "-window", "root", path]); return self.repond(sender, options, 0, {"uri": GLib.filename_to_uri(path, None)})
    # Un vrai flux PipeWire, celui que donne « portail.sh » ; son numéro est dans $PILOTE/noeud.
    S = "org.freedesktop.portal.ScreenCast"
    @dbus.service.method(S, in_signature="a{sv}", out_signature="o", sender_keyword="sender")
    def CreateSession(self, options, sender=None):
        Portail.session = "/org/freedesktop/portal/desktop/session/" + sender[1:].replace(".", "_") + "/" + str(options["session_handle_token"])
        bus.watch_name_owner(sender, lambda o: None if o else dit("partage rendu")); return self.repond(sender, options, 0, {"session_handle": Portail.session})
    @dbus.service.method(S, in_signature="oa{sv}", out_signature="o", sender_keyword="sender")
    def SelectSources(self, session, options, sender=None):
        Portail.fenetre = int(options["types"]) == 2; dit("partage", "fenêtre" if Portail.fenetre else "écrans", "pointeur", int(options["cursor_mode"]), "jeton", str(options.get("restore_token", "—")), "garde", int(options.get("persist_mode", 0))); return self.repond(sender, options, 0, {})
    @dbus.service.method(S, in_signature="osa{sv}", out_signature="o", sender_keyword="sender")
    def Start(self, session, parent, options, sender=None):
        if Portail.refuse: dit("partage refusé"); return self.repond(sender, options, 1, {})
        about = {} if Portail.fenetre else {"position": dbus.Struct((dbus.Int32(0), dbus.Int32(0)), signature="ii"), "size": dbus.Struct((dbus.Int32(1280 if Portail.un else 2240), dbus.Int32(1080)), signature="ii")}
        node = dbus.UInt32(int(open(os.environ["PILOTE"] + "/noeud").read()))
        return self.repond(sender, options, 0, {"streams": dbus.Array([dbus.Struct((node, dbus.Dictionary(about, signature="sv")), signature="ua{sv}")], signature="(ua{sv})"), "restore_token": "jeton-1"})
    un = False
    @dbus.service.method(S, in_signature="oa{sv}", out_signature="h")
    def OpenPipeWireRemote(self, session, options):
        s = socket.socket(socket.AF_UNIX); s.connect(os.environ["XDG_RUNTIME_DIR"] + "/pipewire-0"); return dbus.types.UnixFd(s)
    def ferme(self): bus.send_message(dbus.lowlevel.SignalMessage(Portail.session, "org.freedesktop.portal.Session", "Closed"))
def own(name, path, kind): keep.append((dbus.service.BusName(name, bus), kind(bus, path)))
keep = []
own(W, "/StatusNotifierWatcher", Watcher); own("org.freedesktop.Notifications", "/org/freedesktop/Notifications", Notes); own("org.freedesktop.ScreenSaver", "/org/freedesktop/ScreenSaver", Veille); own("org.freedesktop.FileManager1", "/org/freedesktop/FileManager1", Files)
if "portail" in sys.argv: own("org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop", Portail)
def menu():
    s, path = items[-1]
    m = bus.get_object(s, bus.get_object(s, path).Get("org.kde.StatusNotifierItem", "Menu", dbus_interface="org.freedesktop.DBus.Properties")); return dbus.Interface(m, "com.canonical.dbusmenu")
def lignes(n, d=0):
    i, p, kids = n
    if d: yield int(i), str(p.get("label", "—")), d, p
    for k in kids: yield from lignes(k, d + 1)
def ordre(l):
    try:
        if l == "clic": s, path = items[-1]; dbus.Interface(bus.get_object(s, path), "org.kde.StatusNotifierItem").Activate(0, 0)
        elif l == "image":
            s, path = items[-1]; p = dbus.Interface(bus.get_object(s, path), "org.freedesktop.DBus.Properties").GetAll("org.kde.StatusNotifierItem"); dit("icône :", str(p["ToolTip"][2]), [(int(w), int(h), bytes(b)[w * 4 * (h // 2) + w * 2:][:4].hex()) for w, h, b in p["IconPixmap"]], str(p["Status"]))
        elif l in ("refuse", "accepte"): Portail.refuse = l == "refuse"
        elif l in ("un écran", "tous les écrans"): Portail.un = l == "un écran"
        elif l == "ferme": keep[-1][1].ferme()
        elif l == "lire":
            m = menu(); m.AboutToShow(0)
            for i, t, d, p in lignes(m.GetLayout(0, -1, [])[1]): dit("  " * d + t, *[f"{k}={v}" for k, v in p.items() if k in ("enabled", "toggle-state")])
        elif l.startswith("menu "):
            m = menu(); m.AboutToShow(0); i = next(i for i, t, d, p in lignes(m.GetLayout(0, -1, [])[1]) if l[5:] in t); m.Event(i, "clicked", dbus.Int32(0, variant_level=1), 0); dit("choisi", l[5:])
    except Exception as e: dit("échec", l, repr(e))
def lis():
    for l in sys.stdin: GLib.idle_add(ordre, l.strip())
threading.Thread(target=lis, daemon=True).start()
dit("prêt"); GLib.MainLoop().run()
