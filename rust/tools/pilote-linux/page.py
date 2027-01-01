# Une page qui défile : lignes toutes différentes. Argument : place « LxH+X+Y ».
import sys, re, gi
gi.require_version("Gtk", "3.0")
from gi.repository import Gtk, Gdk, Pango
w, h, x, y = map(int, re.findall(r"\d+", sys.argv[1] if len(sys.argv) > 1 else "700x600+300+200"))
win = Gtk.Window(title="Page"); win.set_default_size(w, h); win.move(x, y)
view = Gtk.TextView(editable=False, cursor_visible=False); view.modify_font(Pango.FontDescription("DejaVu Sans 16"))
noms = "corbeau plume encre ambre capture ecran fenetre bureau souris clavier page image".split()
view.get_buffer().set_text("\n".join(f"Ligne {i} : {noms[i % 12]} {noms[(i * 7 + 3) % 12]} {i * 37 % 1000}" for i in range(1, 81)))
bar = Gtk.ScrolledWindow(); bar.add(view); box = Gtk.VBox(); button = Gtk.Button(label="Un bouton"); box.pack_start(button, False, False, 0); box.pack_start(bar, True, True, 0)
win.add(box); win.connect("destroy", Gtk.main_quit)
def recu(_w, _c, _x, _y, data, _i, _t): print("depose", data.get_uris(), flush=True)
if "depot" in sys.argv: button.drag_dest_set(Gtk.DestDefaults.ALL, [], Gdk.DragAction.COPY); button.drag_dest_add_uri_targets(); button.connect("drag-data-received", recu)
win.show_all(); Gtk.main()
