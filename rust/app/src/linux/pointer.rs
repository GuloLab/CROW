//! Pointeur de la souris à un instant : sa place à l'écran et son dessin, réduit à ce qui se voit.
use super::{is_wayland, x11::x};
use crate::frozen::Desktop;
use crow_core::{Bitmap, PixelRect};
use std::time::Duration;
use x11rb::protocol::{render::{ConnectionExt as _, CreatePictureAux, PictType}, xfixes::ConnectionExt as _, xproto::*};
use x11rb::connection::Connection;

/// Couleurs prémultipliées.
pub struct Shot { pub place: PixelRect, pixels: Vec<u32> }

impl Shot {
    /// `None` si aucun pointeur n'est visible, ou si le bureau ne le montre pas.
    pub fn take() -> Option<Shot> {
        if is_wayland() { return None; }
        let now = x()?.c.xfixes_get_cursor_image().ok()?.reply().ok()?;
        let width = now.width as usize;
        let mut seen = PixelRect::default();
        for (i, p) in now.cursor_image.iter().enumerate() { if *p != 0 { seen = seen.union(PixelRect::new((i % width) as i32, (i / width) as i32, 1, 1)); } }
        if seen.is_empty() { return None; }
        let pixels = (seen.y..seen.bottom()).flat_map(|y| now.cursor_image[y as usize * width + seen.x as usize..][..seen.width as usize].iter().copied()).collect();
        Some(Shot { place: PixelRect { x: now.x as i32 - now.xhot as i32 + seen.x, y: now.y as i32 - now.yhot as i32 + seen.y, ..seen }, pixels })
    }
    /// Image du pointeur : une image de CROW n'a pas ses couleurs multipliées.
    pub fn over(&self, _desktop: &Desktop) -> Bitmap { Bitmap::from_pixels(&self.pixels.iter().map(|p| plain(*p)).collect::<Vec<_>>(), self.place.width) }
}

/// Délai d'un double-clic : celui de GNOME et de KDE, que rien ne permet de lire partout.
pub fn double_click() -> Duration { Duration::from_millis(400) }
/// Points parcourus depuis l'appel précédent : X11 les donne tous, un par événement.
pub fn passed() -> Vec<(i32, i32)> { vec![(0, 0)] }

/// Pointeurs de la police « cursor » de X11.
pub const MOVE: u16 = 52;
pub const PEN: u16 = 86;
pub const CROSS: u16 = 34;
/// Pointeur montré au-dessus d'une fenêtre que CROW dessine lui-même.
pub fn shape(window: isize, pointer: u16) {
    let Some(x) = x() else { return };
    let (Ok(font), Ok(cursor)) = (x.c.generate_id(), x.c.generate_id()) else { return };
    super::x11::done(x.c.open_font(font, b"cursor"));
    super::x11::done(x.c.create_glyph_cursor(cursor, font, font, pointer, pointer + 1, 0, 0, 0, 65535, 65535, 65535));
    super::x11::done(x.c.change_window_attributes(window as Window, &ChangeWindowAttributesAux::new().cursor(cursor)));
    super::x11::done(x.c.free_cursor(cursor)); // la fenêtre le garde
    super::x11::done(x.c.close_font(font));
}

/// Couleur prémultipliée, rendue à sa valeur.
pub(super) fn plain(p: u32) -> u32 {
    let a = p >> 24;
    let c = |v: u32| ((v & 255) * 255 + a / 2).checked_div(a).unwrap_or(0).min(255);
    a << 24 | c(p >> 16) << 16 | c(p >> 8) << 8 | c(p)
}

/// Donne à une fenêtre la croix du sélecteur, celle de Windows : elle se voit sur tout fond.
pub(super) fn give_cross(window: isize) -> Option<()> {
    let (x, (pixels, side, hot)) = (x()?, cross(super::screens::scale())?);
    let formats = x.c.render_query_pict_formats().ok()?.reply().ok()?.formats;
    let argb = formats.iter().find(|f| f.type_ == PictType::DIRECT && f.depth == 32 && f.direct.alpha_mask == 255 && f.direct.alpha_shift == 24 && f.direct.red_shift == 16)?.id;
    let (image, picture, cursor) = (x.c.generate_id().ok()?, x.c.generate_id().ok()?, x.c.generate_id().ok()?);
    x.c.create_pixmap(32, image, x.root, side as u16, side as u16).ok()?;
    x.put(image, 32, &pixels, side, (0, 0));
    x.c.render_create_picture(picture, image, argb, &CreatePictureAux::new()).ok()?;
    x.c.render_create_cursor(cursor, picture, hot.0, hot.1).ok()?.check().ok()?;
    let _ = x.c.render_free_picture(picture);
    let _ = x.c.free_pixmap(image);
    super::x11::done(x.c.change_window_attributes(window as Window, &ChangeWindowAttributesAux::new().cursor(cursor)));
    super::x11::done(x.c.free_cursor(cursor)); // la fenêtre le garde
    Some(())
}

/// Dessin du fichier .cur dont la taille convient le mieux, et le point visé.
fn cross(scale: f64) -> Option<(Vec<u32>, i32, (u16, u16))> {
    let file: &[u8] = include_bytes!("../../ui/selector.cur");
    let (half, long) = (|at: usize| u16::from_le_bytes([file[at], file[at + 1]]), |at: usize| u32::from_le_bytes([file[at], file[at + 1], file[at + 2], file[at + 3]]) as usize);
    let side = |at: usize| match file[at] { 0 => 256, w => w as i32 };
    let best = (0..half(4) as usize).map(|i| 6 + 16 * i).min_by_key(|at| (side(*at) - (32.0 * scale) as i32).abs())?;
    let (data, side) = (file.get(long(best + 12)..)?.get(..long(best + 8))?, side(best));
    let bytes: Vec<u8> = if data.starts_with(b"\x89PNG") { Bitmap::decode_png(data, 256, 1 << 16).ok()?.with_bytes(<[u8]>::to_vec) } else { (0..side as usize).rev().flat_map(|y| data[40 + y * side as usize * 4..][..side as usize * 4].iter().copied()).collect() }; // sinon, une image à l'envers derrière ses 40 octets d'en-tête
    let pixels = bytes.as_chunks::<4>().0.iter().map(|p| { let a = p[3] as u32; let c = |v: u8| v as u32 * a / 255; a << 24 | c(p[2]) << 16 | c(p[1]) << 8 | c(p[0]) }).collect();
    Some((pixels, side, (half(best + 4), half(best + 6))))
}

#[test]
fn the_cross_of_the_selector_can_be_read() {
    for scale in [1.0, 1.5, 2.0] {
        let (pixels, side, hot) = cross(scale).unwrap();
        assert_eq!(pixels.len(), (side * side) as usize);
        assert!(hot.0 > 0 && (hot.0 as i32) < side && pixels.iter().any(|p| p >> 24 == 255) && pixels.contains(&0), "{side} {hot:?}");
    }
}
