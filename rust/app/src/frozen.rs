//! Écrans, et leur image figée.
use crow_core::{Bitmap, PixelRect};

/// `scale` : 1,5 pour une échelle de 150 %. `white` : blanc SDR en unités scRGB (1 = 80 nits), présent si l'écran est en HDR.
#[derive(Clone, Debug, PartialEq)]
pub struct Display { pub handle: isize, pub name: String, pub bounds: PixelRect, pub scale: f64, pub white: Option<f32> }

/// Image figée d'un écran : 0xFFRRGGBB, lignes contiguës.
pub struct Screen { pub display: Display, pub pixels: Vec<u32> }

impl Screen {
    pub fn row(&self, y: i32) -> &[u32] { let w = self.display.bounds.width as usize; &self.pixels[y as usize * w..][..w] }
}

/// Image figée de tous les écrans, au même instant.
pub struct Desktop(pub Vec<Screen>);

impl Desktop {
    pub fn bounds(&self) -> PixelRect { self.0.iter().fold(PixelRect::default(), |all, s| all.union(s.display.bounds)) }
    #[cfg(any(windows, test))] // pour les pointeurs qui inversent le fond, que X11 n'a pas
    pub fn at(&self, x: i32, y: i32) -> Option<&Screen> { self.0.iter().find(|s| s.display.bounds.contains(x, y)) }
    #[cfg(any(windows, test))]
    pub fn pixel(&self, x: i32, y: i32) -> Option<u32> { self.at(x, y).map(|s| s.row(y - s.display.bounds.y)[(x - s.display.bounds.x) as usize]) }

    /// Découpe une zone, au besoin à cheval sur plusieurs écrans. Ce qui n'est sur aucun écran est transparent. `None` : zone hors des écrans.
    pub fn crop(&self, area: PixelRect) -> Option<Bitmap> {
        let area = area.intersect(self.bounds());
        if area.is_empty() { return None; }
        let mut out = vec![0u32; area.width as usize * area.height as usize];
        for s in &self.0 {
            let from = s.display.bounds;
            let part = area.intersect(from);
            for y in part.y..part.y + part.height {
                let to = (y - area.y) as usize * area.width as usize + (part.x - area.x) as usize;
                out[to..to + part.width as usize].copy_from_slice(&s.row(y - from.y)[(part.x - from.x) as usize..][..part.width as usize]);
            }
        }
        Some(Bitmap::from_pixels(&out, area.width))
    }
}

/// `bounds` : cadre visible, sans l'ombre ni la bordure invisible. `protected` : son application interdit sa capture.
#[derive(Clone, Debug, PartialEq)]
pub struct WindowInfo { pub handle: isize, pub bounds: PixelRect, pub protected: bool }

/// Fenêtre la plus haute sous ce point, dans une liste qui va de la plus haute à la plus basse.
pub fn window_at(windows: &[WindowInfo], x: i32, y: i32) -> Option<&WindowInfo> { windows.iter().find(|w| w.bounds.contains(x, y)) }

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Issue {
    /// Une fenêtre visible dans la zone interdit sa capture : Windows la rend noire ou l'efface.
    ProtectedWindow,
    /// Centre noir : sans doute une vidéo protégée, que Windows ne signale pas.
    BlackCenter,
}

/// Explique une image noire ou incomplète. `windows` : au moment du gel, de la plus haute à la plus basse.
pub fn issue(image: &Bitmap, area: PixelRect, windows: &[WindowInfo]) -> Option<Issue> {
    if windows.iter().any(|w| w.protected && shows(w, area, windows)) { Some(Issue::ProtectedWindow) } else { has_black_center(image).then_some(Issue::BlackCenter) }
}

// ponytail: grille de points ; une fenêtre dont il ne dépasse qu'un filet peut être manquée.
fn shows(window: &WindowInfo, area: PixelRect, windows: &[WindowInfo]) -> bool {
    const SAMPLES: i32 = 16;
    let part = window.bounds.intersect(area);
    let at = |from: i32, side: i32, i: i32| from + (2 * i + 1) * side / (2 * SAMPLES);
    !part.is_empty() && (0..SAMPLES * SAMPLES).any(|i| window_at(windows, at(part.x, part.width, i % SAMPLES), at(part.y, part.height, i / SAMPLES)) == Some(window))
}

/// Moitié centrale, en largeur et en hauteur. Les vides entre les écrans, transparents, ne comptent pas.
fn has_black_center(image: &Bitmap) -> bool {
    const BLACK_SHARE: f64 = 0.98; // Netflix dans Edge : 99 à 100 % (P-04)
    let (w, h) = (image.width() as usize, image.height() as usize);
    let (width, height) = ((w / 2).max(1), (h / 2).max(1));
    let (mut black, mut opaque) = (0, 0);
    image.with_bytes(|b| for y in 0..height {
        for p in b[((h - height) / 2 + y) * w * 4 + (w - width) / 2 * 4..][..width * 4].as_chunks::<4>().0 {
            if p[3] == 0 { continue; }
            opaque += 1;
            if *p == [0, 0, 0, 255] { black += 1; }
        }
    });
    opaque > 0 && black as f64 >= opaque as f64 * BLACK_SHARE
}

#[cfg(test)]
mod tests {
    use super::*;

    pub fn screen(x: i32, y: i32, width: i32, height: i32, color: u32) -> Screen {
        Screen { display: Display { handle: x as isize, name: format!("{x}"), bounds: PixelRect::new(x, y, width, height), scale: 1.0, white: None }, pixels: vec![color; (width * height) as usize] }
    }

    #[test]
    fn a_zone_across_two_screens_keeps_each_pixel_and_leaves_the_rest_transparent() {
        let desktop = Desktop(vec![screen(-4, 0, 4, 4, 0xFF112233), screen(0, 2, 4, 4, 0xFF445566)]);
        let image = desktop.crop(PixelRect::new(-2, 1, 4, 3)).unwrap();
        assert_eq!((image.width(), image.height()), (4, 3));
        assert_eq!(image.pixels(), [0xFF112233, 0xFF112233, 0, 0, 0xFF112233, 0xFF112233, 0xFF445566, 0xFF445566, 0xFF112233, 0xFF112233, 0xFF445566, 0xFF445566]);
        assert!(desktop.crop(PixelRect::new(50, 50, 4, 4)).is_none());
        assert_eq!(desktop.bounds(), PixelRect::new(-4, 0, 8, 6));
    }

    #[test]
    fn a_protected_window_is_told_only_if_it_shows_in_the_zone() {
        let window = |x: i32, protected| WindowInfo { handle: x as isize, bounds: PixelRect::new(x, 0, 100, 100), protected };
        let (image, area) = (Bitmap::from_pixels(&[0xFFFFFFFF; 16], 4), PixelRect::new(0, 0, 100, 100));
        assert_eq!(issue(&image, area, &[window(0, true)]), Some(Issue::ProtectedWindow));
        assert_eq!(issue(&image, area, &[window(0, false), window(0, true)]), None, "recouverte");
        assert_eq!(issue(&image, area, &[window(50, false), window(0, true)]), Some(Issue::ProtectedWindow));
        assert_eq!(issue(&image, area, &[window(200, true)]), None);
        assert_eq!(issue(&Bitmap::from_pixels(&[0xFF000000; 16], 4), area, &[]), Some(Issue::BlackCenter));
        assert_eq!(issue(&Bitmap::from_pixels(&[0; 16], 4), area, &[]), None, "vide entre les écrans");
    }
}
