//! GIF animé. Chaque image n'écrit que ce qui a changé : l'encodeur de Windows les écrit en entier, dix fois plus lourdes sur un écran qui bouge peu.
use crow_core::geom::round;
use std::{collections::{HashMap, HashSet}, io::{self, Write}};

const SAME: i32 = 6; // écart de couleur ignoré, sur 255 : le bruit de la vidéo

pub struct GifWriter<W: Write> {
    output: W,
    width: usize,
    height: usize,
    repeat: bool,
    shown: Vec<u32>,
    cells: Vec<u8>, // couleur de la palette la plus proche, pour 64 niveaux par canal ; 0 : pas encore cherchée
    waiting: Option<(Vec<u8>, i32)>, // la durée d'une image n'est connue qu'à la suivante
    started: bool,
}

/// Rang d'une couleur parmi 64 niveaux par canal.
fn cell(c: u32) -> usize { (((c >> 16 & 0xFF) >> 2) << 12 | ((c >> 8 & 0xFF) >> 2) << 6 | (c & 0xFF) >> 2) as usize }
fn channels(c: u32) -> [i32; 3] { [(c >> 16 & 0xFF) as i32, (c >> 8 & 0xFF) as i32, (c & 0xFF) as i32] }
fn differs(a: u32, b: u32) -> bool { channels(a).iter().zip(channels(b)).any(|(a, b)| (a - b).abs() > SAME) }

impl<W: Write> GifWriter<W> {
    /// `repeat` : recommencer sans fin ; sinon, le GIF s'arrête sur sa dernière image. Côtés non nuls, 65 535 au plus.
    pub fn new(output: W, width: i32, height: i32, repeat: bool) -> Self {
        let (width, height) = (width as usize, height as usize);
        GifWriter { output, width, height, repeat, shown: vec![0; width * height], cells: vec![0; 1 << 18], waiting: None, started: false }
    }

    /// `pixels` : BGRA (0xAARRGGBB). `at` : heure en centièmes de seconde, l'unité du GIF.
    pub fn add(&mut self, pixels: &[u32], at: i32) -> io::Result<()> {
        let (left, top, right, bottom) = if self.started { self.changed(pixels) } else { (0, 0, self.width, self.height) };
        if right <= left { return Ok(()); } // rien n'a changé : l'image d'avant dure plus longtemps
        let frame = self.encode(pixels, left, top, right - left, bottom - top);
        self.flush(at)?;
        self.waiting = Some((frame, at));
        self.started = true;
        Ok(())
    }

    pub fn finish(mut self, end: i32) -> io::Result<W> {
        self.flush(end)?;
        self.output.write_all(&[0x3B])?;
        self.output.flush()?;
        Ok(self.output)
    }

    fn flush(&mut self, now: i32) -> io::Result<()> {
        let Some((data, since)) = self.waiting.take() else {
            if self.started { return Ok(()); }
            self.output.write_all(b"GIF89a")?;
            let ([wl, wh], [hl, hh]) = ((self.width as u16).to_le_bytes(), (self.height as u16).to_le_bytes());
            self.output.write_all(&[wl, wh, hl, hh, 0x70, 0, 0])?; // huit bits par canal, sans palette commune
            if self.repeat {
                self.output.write_all(&[0x21, 0xFF, 11])?;
                self.output.write_all(b"NETSCAPE2.0")?;
                self.output.write_all(&[3, 1, 0, 0, 0])?; // sans fin
            }
            return Ok(());
        };
        let [low, high] = ((now - since).clamp(2, 0xFFFF) as u16).to_le_bytes(); // plus court, les navigateurs ralentissent à 10 images/s
        self.output.write_all(&[0x21, 0xF9, 4, 0b0000_0101, low, high, 0, 0])?; // l'image reste en place ; la couleur 0 laisse voir la précédente
        self.output.write_all(&data)
    }

    fn changed(&self, pixels: &[u32]) -> (usize, usize, usize, usize) {
        let (mut left, mut top, mut right, mut bottom) = (self.width, self.height, 0, 0);
        for (i, (p, shown)) in pixels.iter().zip(&self.shown).enumerate() {
            if differs(*p, *shown) {
                let (x, y) = (i % self.width, i / self.width);
                (left, top, right, bottom) = (left.min(x), top.min(y), right.max(x + 1), y + 1);
            }
        }
        (left, top, right, bottom)
    }

    fn encode(&mut self, pixels: &[u32], left: usize, top: usize, w: usize, h: usize) -> Vec<u8> {
        let mut part = vec![0u32; w * h]; // 0 : inchangé
        let (mut seen, mut colors) = (HashSet::new(), vec![]);
        for y in 0..h {
            for x in 0..w {
                let i = (top + y) * self.width + left + x;
                if self.started && !differs(pixels[i], self.shown[i]) { continue; }
                let color = pixels[i] | 0xFF00_0000;
                (part[y * w + x], self.shown[i]) = (color, color);
                if seen.insert(color) { colors.push(color); }
            }
        }
        let palette = if colors.len() <= 255 { colors } else { reduce(&part) };

        let mut data = vec![0x2C];
        for v in [left, top, w, h] { data.extend((v as u16).to_le_bytes()); }
        data.push(0x87); // palette de 256 couleurs
        let mut table = [0u8; 768];
        for (i, c) in palette.iter().enumerate() { table[i * 3 + 3..i * 3 + 6].copy_from_slice(&[(c >> 16) as u8, (c >> 8) as u8, *c as u8]); }
        data.extend(table);

        self.cells.fill(0);
        let indexes: Vec<u8> = part.iter().map(|&c| if c == 0 { 0 } else { self.nearest(&palette, c) }).collect();
        compress(&indexes, &mut data);
        data
    }

    fn nearest(&mut self, palette: &[u32], color: u32) -> u8 {
        let cell = cell(color);
        if self.cells[cell] != 0 { return self.cells[cell]; }
        let [r, g, b] = channels(color);
        let away = |c: &u32| { let [pr, pg, pb] = channels(*c); 3 * (pr - r).pow(2) + 4 * (pg - g).pow(2) + 2 * (pb - b).pow(2) };
        let best = (0..palette.len()).min_by_key(|&i| away(&palette[i])).unwrap_or(0);
        self.cells[cell] = (best + 1) as u8;
        self.cells[cell]
    }
}

struct Group {
    cells: Vec<([f64; 3], u32)>,
    mean: [f64; 3],
    widest: usize,
    spread: f64, // nul si une seule couleur
}

impl Group {
    fn new(cells: Vec<([f64; 3], u32)>) -> Group {
        let n: f64 = cells.iter().map(|c| c.1 as f64).sum();
        let (mut mean, mut widest, mut spread) = ([0.0; 3], 0, 0.0);
        for k in 0..3 {
            mean[k] = cells.iter().map(|c| c.0[k] * c.1 as f64).sum::<f64>() / n;
            let s = if cells.len() == 1 { 0.0 } else { cells.iter().map(|c| (c.0[k] - mean[k]) * (c.0[k] - mean[k]) * c.1 as f64).sum() };
            if s > spread { (widest, spread) = (k, s); }
        }
        Group { cells, mean, widest, spread }
    }
}

/// Les 255 couleurs qui trahissent le moins ces pixels : le groupe le plus étalé est coupé en deux, encore et encore. Celle de Windows fait des bandes dans les dégradés.
fn reduce(part: &[u32]) -> Vec<u32> {
    let mut place = HashMap::new();
    let mut sums: Vec<([f64; 3], u32)> = vec![];
    for &p in part.iter().filter(|p| **p != 0) {
        let i = *place.entry(cell(p)).or_insert_with(|| { sums.push(([0.0; 3], 0)); sums.len() - 1 });
        for (sum, v) in sums[i].0.iter_mut().zip(channels(p)) { *sum += v as f64; }
        sums[i].1 += 1;
    }
    let mut groups = vec![Group::new(sums.into_iter().map(|(s, n)| (s.map(|v| v / n as f64), n)).collect())];
    while groups.len() < 255 {
        // ponytail: recherche à la suite, 255 groupes au plus ; un tas si la réduction pèse un jour.
        let (worst, spread) = groups.iter().enumerate().map(|(i, g)| (i, g.spread)).fold((0, 0.0), |best, g| if g.1 > best.1 { g } else { best });
        if spread <= 0.0 { break; }
        let g = groups.swap_remove(worst);
        let (above, below): (Vec<_>, Vec<_>) = g.cells.into_iter().partition(|c| c.0[g.widest] > g.mean[g.widest]);
        groups.extend([above, below].into_iter().filter(|side| !side.is_empty()).map(Group::new));
    }
    groups.iter().map(|g| { let [r, g, b] = g.mean.map(|v| round(v) as u32); r << 16 | g << 8 | b }).collect()
}

/// LZW, en blocs de 255 octets.
fn compress(indexes: &[u8], to: &mut Vec<u8>) {
    const CLEAR: u32 = 256;
    const END: u32 = 257;
    struct Bits<'a> { to: &'a mut Vec<u8>, block: Vec<u8>, pending: u32, bits: u32, size: u32 }
    impl Bits<'_> {
        fn emit(&mut self, code: u32) {
            self.pending |= code << self.bits;
            self.bits += self.size;
            while self.bits >= 8 {
                self.byte(self.pending as u8);
                self.bits -= 8;
                self.pending >>= 8;
            }
        }
        fn byte(&mut self, b: u8) {
            self.block.push(b);
            if self.block.len() == 255 { self.close(); }
        }
        fn close(&mut self) {
            if self.block.is_empty() { return; }
            self.to.push(self.block.len() as u8);
            self.to.append(&mut self.block);
        }
    }
    let mut next = vec![0u16; 4096 * 256]; // suite connue après une suite et une couleur
    let mut count = 258u32;
    to.push(8);
    let mut out = Bits { to, block: vec![], pending: 0, bits: 0, size: 9 };
    out.emit(CLEAR);
    let mut run = indexes[0] as u32;
    for &c in &indexes[1..] {
        let key = (run << 8 | c as u32) as usize;
        if next[key] != 0 {
            run = next[key] as u32;
            continue;
        }
        out.emit(run);
        if count < 4096 {
            if count == 1 << out.size { out.size += 1; }
            next[key] = count as u16;
            count += 1;
        } else {
            out.emit(CLEAR);
            next.fill(0);
            (out.size, count) = (9, 258);
        }
        run = c as u32;
    }
    out.emit(run);
    if count == 1 << out.size && out.size < 12 { out.size += 1; }
    out.emit(END);
    if out.bits > 0 { out.byte(out.pending as u8); }
    out.close();
    out.to.push(0);
}
