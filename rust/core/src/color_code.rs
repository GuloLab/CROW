//! Couleur libre : son code, et sa place dans le nuancier.
use crate::{Color, geom::round};

pub fn of(c: Color) -> String { format!("#{:02X}{:02X}{:02X}", c.r, c.g, c.b) }

/// Six chiffres hexadécimaux, avec ou sans « # » ; `None` tant que le code est incomplet.
pub fn parse(text: &str) -> Option<Color> {
    let hex = text.trim().trim_start_matches('#');
    if hex.len() != 6 || !hex.bytes().all(|b| b.is_ascii_hexdigit()) { return None; }
    u32::from_str_radix(hex, 16).ok().map(|c| Color::from_u32(0xFF00_0000 | c))
}

/// Couleur du nuancier, comme les dégradés affichés : la teinte change de gauche à droite, du blanc en haut au noir en bas.
/// `x` et `y` de 0 à 1 ; au-delà, le bord.
pub fn at(x: f64, y: f64) -> Color {
    let (x, y) = (x.clamp(0.0, 1.0) * 6.0, y.clamp(0.0, 1.0));
    let level = |v: f64| {
        let v = v.clamp(0.0, 1.0);
        round(255.0 * if y < 0.5 { 1.0 - (1.0 - v) * 2.0 * y } else { v * 2.0 * (1.0 - y) }) as u8
    };
    Color::rgb(level((x - 3.0).abs() - 1.0), level(2.0 - (x - 2.0).abs()), level(2.0 - (x - 4.0).abs()))
}
