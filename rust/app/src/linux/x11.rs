//! Connexion de CROW au serveur X11, et ce que plusieurs modules lui demandent. Une fenêtre fermée au mauvais moment n'est qu'une réponse en moins.
use crow_core::PixelRect;
use std::sync::LazyLock;
use x11rb::{NONE, connection::{Connection, RequestConnection as _}, cookie::VoidCookie, errors::ConnectionError, protocol::{composite::ConnectionExt as _, randr::ConnectionExt as _, xfixes::ConnectionExt as _, xproto::*, xtest::ConnectionExt as _}, rust_connection::RustConnection, wrapper::ConnectionExt as _};

x11rb::atom_manager! {
    pub Atoms: AtomsCookie {
        _GTK_FRAME_EXTENTS, _GTK_THEME_VARIANT, _NET_ACTIVE_WINDOW, _NET_CLIENT_LIST_STACKING, _NET_CURRENT_DESKTOP, _NET_FRAME_EXTENTS, _NET_SUPPORTING_WM_CHECK, _NET_WM_DESKTOP, _NET_WM_MOVERESIZE, _NET_WM_PID, _NET_WM_STATE,
        _NET_WM_STATE_ABOVE, _NET_WM_STATE_FULLSCREEN, _NET_WM_STATE_HIDDEN, _NET_WM_STATE_MAXIMIZED_VERT, _NET_WM_STATE_MODAL, _NET_WM_STATE_SKIP_PAGER, _NET_WM_STATE_SKIP_TASKBAR, _NET_WM_WINDOW_TYPE, _NET_WM_WINDOW_TYPE_DESKTOP, _NET_WM_WINDOW_TYPE_DOCK, _NET_WORKAREA, UTF8_STRING, WM_STATE,
        CLIPBOARD, TARGETS, INCR, CROW_CLIPBOARD, TIMESTAMP, PNG: b"image/png", BMP: b"image/bmp", URIS: b"text/uri-list", GNOME_FILES: b"x-special/gnome-copied-files", PLAIN: b"text/plain;charset=utf-8", TEXT,
    }
}

pub struct X { pub c: RustConnection, pub root: Window, pub screen: usize, pub atoms: Atoms }

/// Celle de tout le programme, utilisable de chaque fil. `None` sans bureau X11.
pub fn x() -> Option<&'static X> { static X11: LazyLock<Option<X>> = LazyLock::new(X::open); X11.as_ref() }

/// Attend que le serveur l'ait fait, ou refusé.
pub fn done(asked: Result<VoidCookie<'_, RustConnection>, ConnectionError>) -> bool { asked.is_ok_and(|c| c.check().is_ok()) }

impl X {
    pub fn open() -> Option<X> {
        let (c, screen) = RustConnection::connect(None).ok()?;
        let (root, atoms) = (c.setup().roots[screen].root, Atoms::new(&c).ok()?.reply().ok()?);
        // Une extension ne sert qu'une fois sa version convenue ; absente, ses appels échouent d'eux-mêmes.
        let _ = c.xfixes_query_version(5, 0).map(|v| v.reply());
        let _ = c.composite_query_version(0, 4).map(|v| v.reply());
        let _ = c.randr_query_version(1, 5).map(|v| v.reply());
        let _ = c.xtest_get_version(2, 2).map(|v| v.reply());
        Some(X { c, root, screen, atoms })
    }

    pub fn atom(&self, name: &str) -> Atom { self.c.intern_atom(false, name.as_bytes()).ok().and_then(|a| a.reply().ok()).map_or(NONE, |a| a.atom) }

    /// Valeurs d'une propriété, vides si elle n'existe pas.
    pub fn values(&self, window: Window, property: Atom) -> Vec<u32> {
        self.c.get_property(false, window, property, AtomEnum::ANY, 0, 4096).ok().and_then(|p| p.reply().ok()).and_then(|p| Some(p.value32()?.collect())).unwrap_or_default()
    }
    pub fn set(&self, window: Window, property: Atom, kind: impl Into<Atom>, values: &[u32]) { done(self.c.change_property32(PropMode::REPLACE, window, property, kind, values)); }

    pub fn attributes(&self, window: Window) -> Option<GetWindowAttributesReply> { self.c.get_window_attributes(window).ok()?.reply().ok() }
    pub fn is_viewable(&self, window: Window) -> bool { self.attributes(window).is_some_and(|a| a.map_state == MapState::VIEWABLE) }
    /// Hors du gestionnaire de fenêtres : une barre ou un menu de CROW.
    pub fn is_free(&self, window: Window) -> bool { self.attributes(window).is_some_and(|a| a.override_redirect) }

    /// Contenu d'une fenêtre, sans le cadre que le bureau lui ajoute, et sa profondeur en bits.
    pub fn rect(&self, window: Window) -> Option<(PixelRect, u8)> {
        let size = self.c.get_geometry(window).ok()?.reply().ok()?;
        let at = self.c.translate_coordinates(window, self.root, 0, 0).ok()?.reply().ok()?;
        Some((PixelRect::new(at.dst_x as i32, at.dst_y as i32, size.width as i32, size.height as i32), size.depth))
    }

    /// Fenêtres de premier niveau, de la plus basse à la plus haute.
    pub fn tops(&self) -> Vec<Window> { self.c.query_tree(self.root).ok().and_then(|t| t.reply().ok()).map(|t| t.children).unwrap_or_default() }
    /// Celle qui porte cette fenêtre.
    pub fn frame_of(&self, mut window: Window) -> Window {
        while let Some(t) = self.c.query_tree(window).ok().and_then(|t| t.reply().ok()) && t.parent != self.root && t.parent != NONE { window = t.parent; }
        window
    }

    pub fn pointer(&self) -> Option<QueryPointerReply> { self.c.query_pointer(self.root).ok()?.reply().ok() }

    /// Demande au gestionnaire de fenêtres. Faux s'il n'y en a pas.
    pub fn ask(&self, window: Window, kind: Atom, data: [u32; 5]) -> bool {
        self.has_manager() && done(self.c.send_event(false, self.root, EventMask::SUBSTRUCTURE_REDIRECT | EventMask::SUBSTRUCTURE_NOTIFY, ClientMessageEvent::new(32, window, kind, data)))
    }
    pub fn has_manager(&self) -> bool { !self.values(self.root, self.atoms._NET_SUPPORTING_WM_CHECK).is_empty() }
    /// Une fenêtre peut laisser voir ce qu'elle couvre.
    pub fn has_compositor(&self) -> bool { self.c.get_selection_owner(self.atom(&format!("_NET_WM_CM_S{}", self.screen))).ok().and_then(|o| o.reply().ok()).is_some_and(|o| o.owner != NONE) }

    /// Image d'une partie de l'écran, d'une fenêtre ou d'une image du serveur ; l'opacité n'a de sens que pour une profondeur de 32 bits, rendue aussi.
    // ponytail: par la connexion, sans mémoire partagée : 33 Mo pour un écran 4K, une dizaine de millisecondes ; XShm comme la vidéo si une capture paraît lente.
    pub fn pixels(&self, from: Drawable, part: PixelRect) -> Option<(Vec<u32>, u8)> {
        let image = self.c.get_image(ImageFormat::Z_PIXMAP, from, i16::try_from(part.x).ok()?, i16::try_from(part.y).ok()?, u16::try_from(part.width).ok()?, u16::try_from(part.height).ok()?, !0).ok()?.reply().ok()?;
        let setup = self.c.setup();
        if setup.image_byte_order != ImageOrder::LSB_FIRST || !setup.pixmap_formats.iter().any(|f| f.depth == image.depth && f.bits_per_pixel == 32) { return None; }
        let (red, green, blue) = self.masks(image.visual, image.depth);
        let data = image.data.as_chunks::<4>().0.iter().map(|p| u32::from_le_bytes(*p));
        let pixels = if (red, green, blue) != (0xFF0000, 0xFF00, 0xFF) { data.map(|p| 0xFF000000 | channel(p, red) << 16 | channel(p, green) << 8 | channel(p, blue)).collect() } // écran à 10 bits par couleur
            else if image.depth == 32 { data.collect() } else { data.map(|p| p | 0xFF000000).collect() };
        Some((pixels, image.depth))
    }
    fn masks(&self, visual: Visualid, depth: u8) -> (u32, u32, u32) {
        let of = self.c.setup().roots[self.screen].allowed_depths.iter().filter(|d| d.depth == depth).flat_map(|d| &d.visuals);
        of.clone().find(|v| v.visual_id == visual).or_else(|| of.clone().next()).map_or((0xFF0000, 0xFF00, 0xFF), |v| (v.red_mask, v.green_mask, v.blue_mask))
    }

    /// Recopie ces pixels dans une fenêtre ou une image du serveur, en autant d'envois qu'il en faut.
    pub fn put(&self, to: Drawable, depth: u8, pixels: &[u32], width: i32, at: (i32, i32)) -> bool {
        let (red, green, blue) = self.masks(NONE, depth);
        let deep: Vec<u32>; // écran à 10 bits par couleur
        let pixels = if (red, green, blue) == (0xFF0000, 0xFF00, 0xFF) { pixels } else {
            deep = pixels.iter().map(|p| spread(p >> 16, red) | spread(p >> 8, green) | spread(*p, blue)).collect();
            &deep
        };
        let Ok(gc) = self.c.generate_id() else { return false };
        let _ = self.c.create_gc(gc, to, &CreateGCAux::new()).map(VoidCookie::ignore_error);
        let most = (self.c.maximum_request_bytes() - 64) / (width as usize * 4);
        let mut y = at.1;
        for part in pixels.chunks(most * width as usize) {
            let bytes = unsafe { std::slice::from_raw_parts(part.as_ptr().cast::<u8>(), part.len() * 4) };
            let rows = (part.len() / width as usize) as i32;
            let _ = self.c.put_image(ImageFormat::Z_PIXMAP, to, gc, width as u16, rows as u16, at.0 as i16, y as i16, 0, depth, bytes).map(VoidCookie::ignore_error);
            y += rows;
        }
        done(self.c.free_gc(gc))
    }

    /// Programme à qui est cette fenêtre ; 0 s'il ne le dit pas.
    pub fn process_of(&self, window: Window) -> u32 { self.values(window, self.atoms._NET_WM_PID).first().copied().unwrap_or(0) }
}

fn channel(pixel: u32, mask: u32) -> u32 {
    if mask == 0 { return 0; }
    let shift = mask.trailing_zeros();
    let most = (mask >> shift) as u64;
    ((((pixel & mask) >> shift) as u64 * 255 + most / 2) / most) as u32 // au plus près : une couleur de 8 bits revient exacte
}

/// Le contraire : cette couleur de 8 bits à la place qu'elle a sur cet écran.
fn spread(color: u32, mask: u32) -> u32 {
    if mask == 0 { return 0; }
    let shift = mask.trailing_zeros();
    ((((color & 255) as u64 * (mask >> shift) as u64 + 127) / 255) as u32) << shift
}

/// Clavier de ce bureau : les noms de chaque touche.
pub struct Keyboard { first: u8, names: Vec<Keysym>, wide: usize }
pub fn keyboard(c: &RustConnection) -> Option<Keyboard> {
    let (first, last) = (c.setup().min_keycode, c.setup().max_keycode);
    let all = c.get_keyboard_mapping(first, last - first + 1).ok()?.reply().ok()?;
    Some(Keyboard { first, wide: all.keysyms_per_keycode as usize, names: all.keysyms })
}
impl Keyboard {
    /// Touche de ce code Windows, d'après son nom ; `None` si elle n'est pas sur ce clavier.
    pub fn code_of(&self, key: crow_core::hotkey::Key) -> Option<u8> {
        let symbol = symbol(key)?;
        (0..self.wide).find_map(|level| self.names.chunks(self.wide).position(|k| k.get(level) == Some(&symbol))).map(|i| self.first + i as u8) // le premier niveau d'abord, comme XKeysymToKeycode
    }
}

/// Nom de la touche pour X11 ; aucun pour celles dont la place dépend du clavier, qu'il vaut mieux refuser que confondre.
fn symbol(key: crow_core::hotkey::Key) -> Option<u32> {
    Some(match key.code() as u32 {
        c @ 0x70..=0x87 => 0xFFBE + c - 0x70, // F1 à F24
        c @ 0x41..=0x5A => c + 0x20,          // lettres
        c @ 0x30..=0x39 => c,
        c @ 0x60..=0x69 => 0xFFB0 + c - 0x60, // pavé numérique
        c @ 0x25..=0x28 => 0xFF51 + c - 0x25, // gauche, haut, droite, bas
        0x2C => 0xFF61, 0x2D => 0xFF63, 0x2E => 0xFFFF, 0x24 => 0xFF50, 0x21 => 0xFF55, 0x22 => 0xFF56, 0x23 => 0xFF57, // Impr. écran, Inser, Suppr, début, pages, fin
        0x0D => 0xFF0D, 0x1B => 0xFF1B, 0x20 => 0x20, 0x08 => 0xFF08, 0x09 => 0xFF09, 0x13 => 0xFF13,
        0x6A => 0xFFAA, 0x6B => 0xFFAB, 0x6D => 0xFFAD, 0x6E => 0xFFAE, 0x6F => 0xFFAF,
        _ => return None,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crow_core::hotkey::Key;

    #[test]
    fn a_ten_bit_screen_gives_eight_bit_colors() {
        assert_eq!(channel(0x3FFu32 << 20, 0x3FF00000), 255);
        assert_eq!(channel(0x200 << 10, 0xFFC00), 128);
        assert_eq!((channel(0x12AB34, 0xFF00), channel(0xFFFF, 0)), (0xAB, 0));
        for mask in [0x3FF00000, 0xFFC00, 0x3FF, 0xFF00] { assert!((0..256).all(|c| channel(spread(c, mask), mask) == c)); }
    }

    #[test]
    fn x11_knows_the_keys_by_their_names() {
        let of = |name| symbol(Key::from_name(name).unwrap());
        assert_eq!([of("F1"), of("F24"), of("A"), of("D5"), of("NumPad9"), of("Snapshot"), of("Delete"), of("Down")], [0xFFBE, 0xFFD5, 0x61, 0x35, 0xFFB9, 0xFF61, 0xFFFF, 0xFF54].map(Some));
        assert_eq!(of("Oem1"), None, "sa place dépend du clavier");
    }
}
