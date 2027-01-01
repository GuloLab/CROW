//! Fige les écrans. Sous X11, CROW lit lui-même leur image ; sous Wayland, il la demande au bureau.
use super::{cast, foreground, is_wayland, pointer, portal, screens, snapshot, surface::{is_ours, set_ratio}, x11::{X, done, x}};
use crate::{frozen::{Desktop, Display, Screen}, names::TEST};
use crow_core::{Bitmap, Fault, PixelRect};
pub use crow_core::Result;
use x11rb::{connection::Connection, protocol::{composite::{ConnectionExt as _, Redirect}, xproto::*}};

/// À dire quand une capture échoue.
pub const FAILED: &str = crow_core::strings::CAPTURE_REFUSED;

fn refused() -> Fault { std::io::Error::other("image refusée").into() }

#[derive(Default)]
pub struct Capturer;

impl Capturer {
    pub fn prepare(&self) -> Result<()> { Ok(()) }

    /// Fige tous les écrans, ou ceux qui sont donnés ; un écran débranché depuis sa lecture est absent du résultat. Sous Wayland, toujours tous ; aucun si l'utilisateur a refusé.
    pub fn freeze(&self, displays: &[Display]) -> Result<Desktop> {
        if TEST.is_some() { return Ok(Desktop(displays.iter().map(super::fake::screen).collect())); }
        foreground::settle();
        if is_wayland() {
            let Some(image) = portal::shoot()? else { return Ok(Desktop(vec![])) };
            return Ok(split(&image, screens::whole().width, screens::all));
        }
        let x = x().ok_or_else(refused)?;
        let whole = x.rect(x.root).ok_or_else(refused)?.0;
        let all = displays.iter().fold(PixelRect::default(), |all, d| all.union(d.bounds)).intersect(whole);
        let pixels = x.pixels(x.root, all).ok_or_else(refused)?.0;
        let desktop = cut(&pixels, all, displays.to_vec());
        if desktop.0.is_empty() { Err(refused()) } else { Ok(desktop) }
    }

    /// Une fenêtre seule et entière, même recouverte (CAP-17), si le bureau garde l'image de chacune.
    pub fn window(&self, handle: isize) -> Result<Bitmap> {
        if TEST.is_some() { return self.zone(snapshot::bounds(handle).unwrap_or_default()); }
        let x = x().filter(|_| !is_wayland()).ok_or_else(refused)?;
        let kept = Kept::of(x, x.frame_of(handle as Window)).ok_or_else(refused)?;
        let at = snapshot::place(x, handle as Window).ok_or_else(refused)?.intersect(kept.place);
        let (pixels, depth) = kept.pixels(at).ok_or_else(refused)?;
        Ok(Bitmap::from_pixels(&if depth == 32 { pixels.into_iter().map(pointer::plain).collect() } else { pixels }, at.width))
    }

    /// Cette zone telle qu'elle est maintenant, sans les barres de CROW : ce qu'elles couvrent est redessiné d'après les fenêtres du dessous, que `keep_all` fait garder.
    pub fn zone(&self, zone: PixelRect) -> Result<Bitmap> {
        let displays: Vec<_> = screens::all().into_iter().filter(|d| !d.bounds.intersect(zone).is_empty()).collect();
        if TEST.is_some() { return self.freeze(&displays)?.crop(zone).ok_or_else(refused); }
        foreground::settle();
        if is_wayland() { return cast::picture(zone); } // l'accord donné pour une page qui défile
        let x = x().ok_or_else(refused)?;
        let zone = zone.intersect(x.rect(x.root).ok_or_else(refused)?.0);
        let mut pixels = x.pixels(x.root, zone).ok_or_else(refused)?.0;
        let tops = x.tops();
        for mine in &tops {
            if !is_ours(*mine as isize) || !x.is_viewable(*mine) { continue; }
            let hole = x.rect(*mine).map_or(PixelRect::default(), |r| r.0).intersect(zone);
            if hole.is_empty() { continue; }
            let index = |x: i32, y: i32| ((y - zone.y) * zone.width + x - zone.x) as usize;
            let beside = if hole.x > zone.x { hole.x - 1 } else if hole.right() < zone.right() { hole.right() } else { zone.x };
            let near = pixels[index(beside, hole.y)]; // le fond du bureau, si aucune fenêtre n'est dessous
            for y in hole.y..hole.bottom() { pixels[index(hole.x, y)..][..hole.width as usize].fill(near); }
            for top in &tops {
                if is_ours(*top as isize) || !x.attributes(*top).is_some_and(|a| a.map_state == MapState::VIEWABLE && a.class == WindowClass::INPUT_OUTPUT) { continue; }
                let Some((kept, part)) = Kept::of(x, *top).map(|k| { let part = k.place.intersect(hole); (k, part) }).filter(|k| !k.1.is_empty()) else { continue };
                let Some((from, depth)) = kept.pixels(part) else { continue };
                for (y, row) in (part.y..).zip(from.chunks(part.width as usize)) {
                    for (to, p) in pixels[index(part.x, y)..].iter_mut().zip(row) { *to = if depth == 32 { over(*p, *to) } else { *p }; }
                }
            }
        }
        Ok(Bitmap::from_pixels(&pixels, zone.width))
    }

    /// Fait garder au serveur l'image entière de chaque fenêtre, même sans effets visuels. À demander avant qu'une barre de CROW n'en couvre une.
    pub fn keep_all(&self, on: bool) {
        if is_wayland() { if !on { cast::forget(); } return; }
        let Some(x) = x().filter(|_| TEST.is_none()) else { return };
        done(if on { x.c.composite_redirect_subwindows(x.root, Redirect::AUTOMATIC) } else { x.c.composite_unredirect_subwindows(x.root, Redirect::AUTOMATIC) });
    }

    pub fn release(&self) {}
}

/// Image d'une fenêtre de premier niveau, telle que le serveur la garde.
struct Kept<'a> { x: &'a X, image: Pixmap, place: PixelRect }

impl<'a> Kept<'a> {
    fn of(x: &'a X, top: Window) -> Option<Kept<'a>> {
        let g = x.c.get_geometry(top).ok()?.reply().ok()?;
        let image = x.c.generate_id().ok()?;
        if !done(x.c.composite_name_window_pixmap(top, image)) { return None; }
        let border = 2 * g.border_width as i32; // il en fait partie
        Some(Kept { x, image, place: PixelRect::new(g.x as i32, g.y as i32, g.width as i32 + border, g.height as i32 + border) })
    }
    fn pixels(&self, part: PixelRect) -> Option<(Vec<u32>, u8)> { self.x.pixels(self.image, PixelRect { x: part.x - self.place.x, y: part.y - self.place.y, ..part }) }
}
impl Drop for Kept<'_> { fn drop(&mut self) { done(self.x.c.free_pixmap(self.image)); } }

/// Une couleur prémultipliée posée sur une couleur opaque.
fn over(front: u32, back: u32) -> u32 {
    let left = 255 - (front >> 24);
    (0..24).step_by(8).fold(0xFF000000, |all, s| all | ((front >> s & 255) + (back >> s & 255) * left / 255).min(255) << s)
}

/// Une image de tout le bureau, dont les écrans ne sont connus qu'à l'échelle des fenêtres. Elle donne celle de tout le reste.
fn split(image: &Bitmap, width: i32, displays: impl FnOnce() -> Vec<Display>) -> Desktop {
    set_ratio(image.width() as f64 / width.max(1) as f64);
    let displays = displays();
    let all = displays.iter().fold(PixelRect::default(), |all, d| all.union(d.bounds));
    let place = PixelRect::new(all.x, all.y, image.width(), image.height());
    cut(&image.pixels(), place, displays.into_iter().map(|d| Display { bounds: d.bounds.intersect(place), ..d }).collect())
}

/// `place` : celle de l'image entière.
fn cut(pixels: &[u32], place: PixelRect, displays: Vec<Display>) -> Desktop {
    Desktop(displays.into_iter().filter(|d| !d.bounds.is_empty() && d.bounds.intersect(place) == d.bounds).map(|d| {
        let b = d.bounds;
        let pixels = (b.y..b.bottom()).flat_map(|y| pixels[((y - place.y) * place.width + b.x - place.x) as usize..][..b.width as usize].iter().map(|p| p | 0xFF000000)).collect();
        Screen { display: d, pixels }
    }).collect())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::windows::surface::{ratio, scaled};

    #[test]
    fn a_translucent_window_is_laid_over_what_it_covers() {
        assert_eq!(over(0x80000080, 0xFFFFFFFF), 0xFF7F7FFF);
        assert_eq!((over(0xFF112233, 0xFFFFFFFF), over(0, 0xFF445566)), (0xFF112233, 0xFF445566));
    }

    #[test]
    fn the_image_of_a_wayland_desktop_gives_the_place_of_its_screens() {
        let places = [PixelRect::new(0, 0, 3, 2), PixelRect::new(3, 0, 3, 2)]; // à 150 %, côte à côte
        let image = Bitmap::from_pixels(&(0..9 * 3).map(|i| 0xFF000000 | i).collect::<Vec<u32>>(), 9);
        let desktop = split(&image, 6, || places.iter().map(|p| Display { handle: 0, name: String::new(), bounds: scaled(*p, ratio()), scale: 1.0, white: None }).collect());
        set_ratio(1.0);
        assert_eq!(desktop.0.iter().map(|s| s.display.bounds).collect::<Vec<_>>(), [PixelRect::new(0, 0, 4, 3), PixelRect::new(4, 0, 5, 3)]);
        assert_eq!((desktop.pixel(4, 2), desktop.pixel(5, 0)), (Some(0xFF000000 | 22), Some(0xFF000005)));
    }
}
