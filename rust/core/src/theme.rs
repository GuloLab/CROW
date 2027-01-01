//! Couleurs, trait et police appliqués d'un coup à un schéma (WRT-22).
use crate::{Annotation, Color, Kind, Style, strings, text::DEFAULT_FONT};
use serde::{Deserialize, Serialize};

/// Nombre de thèmes gardés par l'utilisateur.
pub const MAX: usize = 10;

/// Enregistré dans les réglages, avec les noms du C#.
#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "PascalCase")]
pub struct StyleTheme {
    pub name: String,
    /// Contours, flèches et dessins.
    pub line: Color,
    /// Intérieur des formes qui en ont un.
    pub fill: Color,
    /// Textes et bulles.
    pub ink: Color,
    /// Étapes et surligneur.
    pub accent: Color,
    #[serde(serialize_with = "crate::json::number")]
    pub thickness: f64,
    pub shadow: bool,
    pub font: String,
}

/// Les thèmes livrés avec CROW.
pub fn built_in() -> [StyleTheme; 5] {
    let theme = |name: &str, line: u32, fill: u32, ink: u32, accent: u32, shadow| {
        let c = |rgb: u32| Color::from_u32(0xFF00_0000 | rgb);
        StyleTheme { name: name.into(), line: c(line), fill: c(fill), ink: c(ink), accent: c(accent), thickness: 4.0, shadow, font: DEFAULT_FONT.into() }
    };
    [
        theme(strings::THEME_CROW, 0x15181E, 0xFFFFFF, 0x15181E, 0xFFB000, false),
        theme(strings::THEME_RED, 0xE53935, 0xFDECEC, 0xB3261E, 0xE53935, false),
        theme(strings::THEME_BLUE, 0x1E73E8, 0xE8F1FD, 0x0B4DA8, 0x1E73E8, false),
        theme(strings::THEME_GREEN, 0x2E9E44, 0xE7F6EA, 0x1B6B2D, 0x2E9E44, false),
        theme(strings::THEME_NIGHT, 0xF6F7F9, 0x2A303B, 0xF6F7F9, 0xFFB000, true),
    ]
}

impl StyleTheme {
    pub fn on_shapes(&self, s: &Style) -> Style { Style { color: self.line, thickness: self.thickness, shadow: self.shadow, fill: s.fill.map(|_| self.fill), ..s.clone() } }
    pub fn on_bubbles(&self, s: &Style) -> Style { Style { color: self.ink, fill: Some(self.fill), shadow: self.shadow, ..s.clone() } }

    /// L'annotation aux couleurs du thème. Ce qui porte un sens propre garde le sien : masque, effet, tampon, image.
    pub fn on(&self, annotation: &Annotation) -> Annotation {
        let mut a = annotation.clone();
        let faded = |c: Color, old: Color| c.with_alpha(old.a); // chacun garde son opacité
        let s = &mut a.style;
        match &mut a.kind {
            Kind::Shape { .. } | Kind::Arrow { .. } | Kind::Stroke { highlighter: false, .. } | Kind::Lens { .. } => {
                *s = Style { color: faded(self.line, s.color), fill: s.fill.map(|f| faded(self.fill, f)), thickness: self.thickness, shadow: self.shadow, ..s.clone() };
            }
            Kind::Text { font, .. } => {
                *font = self.font.clone();
                *s = Style { color: faded(self.ink, s.color), fill: s.fill.map(|f| faded(self.fill, f)), shadow: self.shadow, ..s.clone() };
            }
            Kind::Step { .. } => { s.color = faded(self.accent, s.color); s.shadow = self.shadow; }
            Kind::Stroke { .. } => s.color = faded(self.accent, s.color),
            _ => {}
        }
        a
    }
}
