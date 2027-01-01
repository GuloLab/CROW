//! Conversion scRGB demi-flottant vers sRGB 8 bits : le blanc SDR de l'écran devient 255 (ARCH § 4.3).
//! Les composantes arrivent sous forme de bits (`u16`), quatre par pixel, rouge d'abord ; les pixels sortent en 0xAARRGGBB.
use crate::stitcher::by_bands;

pub struct HdrToSdr {
    white: f32,
    limit: i16,
    table: Box<[u8]>, // une entrée par valeur demi-flottante : évite une puissance par composante
}

impl HdrToSdr {
    /// `white` : blanc SDR en unités scRGB, 1 = 80 nits.
    pub fn new(white: f32) -> HdrToSdr {
        // Les négatifs (bit de signe) sont hors de l'espace sRGB et restent à 0.
        let table = (0..=u16::MAX).map(|i| if i <= i16::MAX as u16 { encode(half(i) / white) } else { 0 }).collect();
        HdrToSdr { white, limit: nearest_half(white) as i16, table }
    }

    /// Une ligne : `rgba` compte quatre valeurs par pixel de `bgra`.
    pub fn convert(&self, rgba: &[u16], bgra: &mut [u32]) {
        for (px, out) in rgba.as_chunks::<4>().0.iter().zip(bgra) {
            // Sur des demi-flottants, comparer les bits signés revient à comparer les valeurs.
            *out = if px[..3].iter().all(|v| *v as i16 <= self.limit) {
                pack(self.table[px[0] as usize], self.table[px[1] as usize], self.table[px[2] as usize])
            } else {
                self.keep_hue(px[0], px[1], px[2])
            };
        }
    }

    /// Une image entière, par bandes sur tous les cœurs. `stride` : valeurs `u16` d'une ligne à la suivante (pas du pilote divisé par deux).
    pub fn convert_image(&self, rgba: &[u16], stride: usize, width: usize, bgra: &mut [u32]) {
        by_bands(bgra, width, |first, part| {
            for (y, row) in (first..).zip(part.chunks_mut(width)) { self.convert(&rgba[y * stride..][..width * 4], row); }
        });
    }

    // Plus lumineux que le blanc SDR : tout est divisé par la composante la plus forte, un orange reste orange.
    fn keep_hue(&self, red: u16, green: u16, blue: u16) -> u32 {
        let finite = |v: u16| { let v = half(v); if v.is_nan() { 0.0 } else { v.clamp(0.0, 65504.0) } };
        let (r, g, b) = (finite(red), finite(green), finite(blue));
        let max = self.white.max(r.max(g.max(b)));
        pack(encode(r / max), encode(g / max), encode(b / max))
    }
}

fn pack(r: u8, g: u8, b: u8) -> u32 { 0xFF00_0000 | (r as u32) << 16 | (g as u32) << 8 | b as u32 }

fn encode(v: f32) -> u8 {
    if v.is_nan() { return 0; }
    let srgb = if v >= 1.0 { 1.0 } else if v <= 0.0031308 { 12.92 * v } else { 1.055 * v.powf(1.0 / 2.4) - 0.055 };
    (255.0 * srgb).round_ties_even() as u8
}

/// Valeur d'un demi-flottant (binary16).
fn half(bits: u16) -> f32 {
    let (sign, exponent, mantissa) = (if bits >> 15 == 1 { -1.0 } else { 1.0 }, (bits >> 10 & 31) as i32, (bits & 1023) as f32);
    sign * match exponent {
        0 => mantissa * 2f32.powi(-24),
        31 => if mantissa == 0.0 { f32::INFINITY } else { f32::NAN },
        _ => (1.0 + mantissa / 1024.0) * 2f32.powi(exponent - 15),
    }
}

/// Le demi-flottant le plus proche d'une valeur positive, au pair à égalité, comme `(Half)white` en C# : la limite peut dépasser le blanc.
fn nearest_half(v: f32) -> u16 {
    let value = |i: u16| if i == 0x7C00 { 65536.0 } else { half(i) as f64 };
    let below = (0..0x7C00).take_while(|i| value(*i) <= v as f64).last().unwrap_or(0);
    let (down, up) = (v as f64 - value(below), value(below + 1) - v as f64);
    if up < down || up == down && below % 2 == 1 { below + 1 } else { below }
}
