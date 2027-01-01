//! Le sélecteur sans sa fenêtre : point visé et zone choisie (souris et clavier), demande de capture, contraintes de zone et traits dessinés.
pub use crate::settings::{CaptureKind, CaptureTarget, CaptureUse, Preset, ZoneShape};
use crate::{Color, PixelRect, Rect, geom::round, strings};
use std::path::PathBuf;

const CLICK_SIZE: i32 = 5; // une main tremble de quelques pixels en cliquant

type At = (i32, i32);

/// Point visé et zone choisie.
pub struct SelectionCursor {
    screens: Vec<PixelRect>,
    under: Box<dyn Fn(At) -> PixelRect>,
    at: At,
    anchor: Option<At>, // coin fixe de la zone ; l'autre est le point visé
    dragging: bool,
    adjusting: bool,
    fresh: bool, // aucun coin n'était posé à l'appui : un simple clic choisit donc la fenêtre
    windows_only: bool,
    picked: Option<At>,
    /// Largeur divisée par hauteur, imposée à la zone tracée ; `None` : libre.
    pub ratio: Option<f64>,
}

impl SelectionCursor {
    /// `screens` : au moins un. `under` : fenêtre ou écran proposé sous un point.
    pub fn new(screens: Vec<PixelRect>, start: At, under: impl Fn(At) -> PixelRect + 'static) -> SelectionCursor {
        let at = nearest(&screens, start);
        SelectionCursor { screens, under: Box::new(under), at, anchor: None, dragging: false, adjusting: false, fresh: false, windows_only: false, picked: None, ratio: None }
    }

    pub fn windows_only(&self) -> bool { self.windows_only }
    /// Ne choisir que des fenêtres : appuyer puis glisser ne trace rien. Une zone déjà commencée est abandonnée.
    pub fn set_windows_only(&mut self, only: bool) {
        if self.dragging { return; }
        (self.windows_only, self.anchor, self.adjusting) = (only, None, false);
    }
    /// Point visé, toujours sur un écran. C'est aussi le coin que déplacent les flèches.
    pub fn at(&self) -> At { self.at }
    /// Faux tant que rien n'est tracé : la sélection est alors la fenêtre survolée.
    pub fn drawing(&self) -> bool { self.anchor.is_some() && !self.clicking() }
    pub fn dragging(&self) -> bool { self.dragging }
    pub fn selection(&self) -> PixelRect { if self.drawing() { self.zone() } else { (self.under)(self.at) } }
    /// Point cliqué, si la zone est une fenêtre ou un écran choisi d'un clic, et non tracée.
    pub fn picked(&self) -> Option<At> { self.picked }

    fn zone(&self) -> PixelRect { self.anchor.map_or_else(PixelRect::default, |a| between(a, self.far(a))) }

    /// Coin opposé au coin fixe : le point visé, ramené aux proportions imposées sans quitter l'écran.
    fn far(&self, a: At) -> At {
        let on = nearest(&self.screens, a); // un coin pris à une fenêtre peut tomber hors des écrans
        let (Some(ratio), Some(screen)) = (self.ratio, self.screens.iter().find(|s| s.contains(on.0, on.1))) else { return self.at };
        let (right, down) = (self.at.0 >= a.0, self.at.1 >= a.1);
        let width = (((self.at.0 - a.0).abs() + 1) as f64).max(((self.at.1 - a.1).abs() + 1) as f64 * ratio);
        let width = width.min(((if right { screen.right() - a.0 } else { a.0 - screen.x + 1 }) as f64).min((if down { screen.bottom() - a.1 } else { a.1 - screen.y + 1 }) as f64 * ratio));
        let (w, h) = ((round(width) as i32).max(1), (round(width / ratio) as i32).max(1));
        (if right { a.0 + w - 1 } else { a.0 - w + 1 }, if down { a.1 + h - 1 } else { a.1 - h + 1 })
    }

    fn clicking(&self) -> bool {
        self.dragging && self.fresh && (self.windows_only || { let z = self.zone(); z.width < CLICK_SIZE && z.height < CLICK_SIZE })
    }
    fn single_pixel(&self) -> bool { let z = self.zone(); z.width < 2 && z.height < 2 }

    /// Déplacement de la souris. Une zone en cours d'ajustement ne la suit que bouton enfoncé.
    pub fn move_to(&mut self, point: At) { if self.dragging || !self.adjusting { self.at = nearest(&self.screens, point); } }

    /// Déplacement au clavier, bloqué au bord des écrans.
    pub fn nudge(&mut self, dx: i32, dy: i32) { (self.at, self.picked) = (nearest(&self.screens, (self.at.0 + dx, self.at.1 + dy)), None); }

    pub fn press(&mut self, point: At) {
        (self.dragging, self.fresh, self.picked) = (true, self.anchor.is_none(), None);
        // Ajustement : la souris saisit le coin le plus proche, le coin opposé devient fixe.
        if self.adjusting {
            let z = self.zone();
            self.anchor = Some((if point.0 * 2 < z.x + z.right() { z.right() - 1 } else { z.x }, if point.1 * 2 < z.y + z.bottom() { z.bottom() - 1 } else { z.y }));
        }
        self.move_to(point);
        self.anchor.get_or_insert(self.at); // déjà posé si un coin a été fixé avec Entrée
    }

    /// `adjust` : garder la zone à l'écran pour l'ajuster. Vrai si la zone est validée.
    pub fn release(&mut self, point: At, adjust: bool) -> bool {
        if !self.dragging { return false; }
        self.move_to(point);
        if self.clicking() { self.take_under(); }
        self.dragging = false;
        if self.single_pixel() { return false; }
        self.adjusting = adjust;
        !adjust
    }

    /// Touche Entrée : fixe un coin, puis valide. Deux fois sur place : comme un clic. Vrai si la zone est validée.
    pub fn confirm(&mut self) -> bool {
        if self.dragging { return false; }
        if self.anchor.is_none() {
            if self.windows_only { self.take_under(); return true; }
            self.anchor = Some(self.at);
            return false;
        }
        if self.single_pixel() && !self.adjusting { self.take_under(); }
        true
    }

    fn take_under(&mut self) {
        self.picked = Some(self.at);
        let r = (self.under)(self.at);
        (self.anchor, self.at) = (Some((r.x, r.y)), (r.right() - 1, r.bottom() - 1));
    }

    /// Touche Tab : les flèches déplacent l'autre coin.
    pub fn swap_corners(&mut self) {
        if !self.dragging && let Some(a) = self.anchor { (self.anchor, self.at) = (Some(self.far(a)), a); }
    }
}

/// Rectangle entre deux pixels, tous deux compris.
pub fn between(a: At, b: At) -> PixelRect { PixelRect::from_edges(a.0.min(b.0), a.1.min(b.1), a.0.max(b.0) + 1, a.1.max(b.1) + 1) }

/// Les écrans ne forment pas toujours un rectangle : le point est ramené sur le plus proche.
fn nearest(screens: &[PixelRect], p: At) -> At {
    screens.iter()
        .map(|s| (p.0.clamp(s.x, s.right() - 1), p.1.clamp(s.y, s.bottom() - 1)))
        .min_by_key(|q| (q.0 as i64 - p.0 as i64).pow(2) + (q.1 as i64 - p.1 as i64).pow(2))
        .expect("au moins un écran")
}

// --- Demande de capture ---

#[derive(Clone, Debug, Default, PartialEq)]
pub struct CaptureRequest {
    pub kind: CaptureKind,
    pub usage: CaptureUse,
    pub shape: Option<ZoneShape>,
    /// Avec ou sans le pointeur ; `None` : selon les réglages.
    pub pointer: Option<bool>,
    pub target: CaptureTarget,
    /// Fichier où enregistrer l'image ; `None` : dans le dossier des images.
    pub output: Option<PathBuf>,
}

impl Preset {
    pub fn request(&self) -> CaptureRequest {
        let shape = self.shape.filter(|s| self.kind == CaptureKind::Zone && s.is_valid());
        CaptureRequest { kind: self.kind, usage: self.usage, shape, pointer: Some(self.pointer), target: self.target, output: None }
    }
}

impl ZoneShape {
    const fn new(width: i32, height: i32, fixed: bool) -> ZoneShape { ZoneShape { width, height, fixed } }
    pub const CHOICES: [ZoneShape; 9] = [
        Self::new(1, 1, false), Self::new(4, 3, false), Self::new(3, 2, false), Self::new(16, 9, false), Self::new(9, 16, false),
        Self::new(800, 600, true), Self::new(1280, 720, true), Self::new(1920, 1080, true), Self::new(1080, 1080, true),
    ];
    pub fn is_valid(&self) -> bool { (1..=32000).contains(&self.width) && (1..=32000).contains(&self.height) }
    /// « 16:9 » ou « 1280 × 720 ».
    pub fn display(&self) -> String { if self.fixed { strings::format(strings::SELECTOR_SIZE, &[&self.width, &self.height]) } else { format!("{}:{}", self.width, self.height) } }
}

// --- Traits du sélecteur : toujours un cœur clair et un bord d'encre, l'un des deux se voit sur n'importe quel fond (NFR-06) ---

pub const INK: Color = Color::rgb(0x15, 0x18, 0x1E);
pub const PLUME: Color = Color::rgb(0xF6, 0xF7, 0xF9);
pub const AMBER: Color = Color::rgb(0xFF, 0xB0, 0x00);
/// Rouge de l'enregistrement, à peine assombri : un texte blanc y fait 5:1.
pub const RED: Color = Color::rgb(0xD3, 0x2F, 0x33);
/// Fond d'un bouton d'une barre, sur un thème clair comme sur un sombre.
pub const HOVER: Color = Color::argb(0x38, 0x80, 0x88, 0x94);
/// Contour des étiquettes, celui de la barre de modes.
pub const EDGE: Color = Color::rgb(0x5A, 0x62, 0x70);

/// Épaisseur d'un trait en pixels physiques : impaire, pour qu'il soit centré sur le pixel visé.
pub fn core_width(scale: f64) -> i32 { if scale < 2.0 { 1 } else { 3 } }

/// Cadre, crochets d'angle et repères du milieu, à l'extérieur de la zone. `pixel` : taille d'un pixel physique.
pub fn frame(z: Rect, pixel: f64) -> Vec<(Color, Rect)> {
    let t = round(1.0 / pixel).max(1.0) * pixel;
    let mut all: Vec<(Color, Rect)> = [(INK, 2.0 * t), (PLUME, t)].into_iter().flat_map(|(color, thick)| around(z, thick).map(|r| (color, r))).collect();
    let (w, h) = ((20.0 * t).min(z.width / 3.0), (20.0 * t).min(z.height / 3.0));
    // Repères du milieu : absents d'un petit côté, où ils toucheraient les crochets.
    let length = 20.0 * t;
    let middle = |from: f64, side: f64| round((from + (side - length) / 2.0) / pixel) * pixel;
    let (mid_x, mid_y) = (middle(z.x, z.width), middle(z.y, z.height));
    for (color, thick, edge) in [(INK, 4.0 * t, t), (AMBER, 3.0 * t, 0.0)] {
        if z.width >= 4.0 * length {
            all.extend([z.y - thick, z.bottom()].map(|y| (color, Rect::new(mid_x - edge, y, length + 2.0 * edge, thick))));
        }
        if z.height >= 4.0 * length {
            all.extend([z.x - thick, z.right()].map(|x| (color, Rect::new(x, mid_y - edge, thick, length + 2.0 * edge))));
        }
        for right in [false, true] {
            for bottom in [false, true] {
                let (x, y) = (if right { z.right() } else { z.x - thick }, if bottom { z.bottom() } else { z.y - thick });
                all.push((color, Rect::new(if right { z.right() - w - edge } else { z.x - thick }, y, w + thick + edge, thick)));
                all.push((color, Rect::new(x, if bottom { z.bottom() - h - edge } else { z.y - thick }, thick, h + thick + edge)));
            }
        }
    }
    all
}

/// Les quatre côtés d'un anneau autour de la zone.
fn around(z: Rect, o: f64) -> [Rect; 4] {
    [
        Rect::new(z.x - o, z.y - o, z.width + 2.0 * o, o),
        Rect::new(z.x - o, z.bottom(), z.width + 2.0 * o, o),
        Rect::new(z.x - o, z.y - o, o, z.height + 2.0 * o),
        Rect::new(z.right(), z.y - o, o, z.height + 2.0 * o),
    ]
}
