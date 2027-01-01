//! Assemble les images successives d'une page qui défile vers le bas (CAP-12).
use crate::Bitmap;

const STRIPS: usize = 16; // colonnes comparées séparément : une barre de défilement ou une publicité animée n'en gêne qu'une ou deux
const MAX_HEIGHT: usize = 30_000; // un projet en accepte 32 768

/// Répartit les rangées (`row` éléments chacune) entre les cœurs. `work` reçoit le numéro de la première rangée de sa part.
pub(crate) fn by_bands<T: Send>(data: &mut [T], row: usize, work: impl Fn(usize, &mut [T]) + Sync) {
    if data.is_empty() { return; }
    let rows = (data.len() / row).div_ceil(std::thread::available_parallelism().map_or(4, |n| n.get())).max(1);
    std::thread::scope(|s| {
        for (i, part) in data.chunks_mut(rows * row).enumerate() {
            let work = &work;
            s.spawn(move || work(i * rows, part));
        }
    });
}

/// Image et empreinte de chacune de ses cellules, d'une ligne de haut et d'une bande de large.
pub struct Frame {
    pixels: Vec<u32>,
    width: usize,
    height: usize,
    cells: Vec<u64>,
    /// D'une seule couleur, ou pareille à celle du dessus comme dans une barre de défilement : ne renseigne pas sur le déplacement.
    flat: Vec<bool>,
}

impl Frame {
    pub fn new(image: &Bitmap) -> Frame {
        let (pixels, width, height) = (image.pixels(), image.width() as usize, image.height() as usize);
        let mut hashed = vec![(0u64, false); height * STRIPS];
        by_bands(&mut hashed, STRIPS, |first, part| {
            for (y, row) in (first..).zip(part.chunks_mut(STRIPS)) {
                for (s, out) in row.iter_mut().enumerate() {
                    let cell = &pixels[y * width + s * width / STRIPS..y * width + (s + 1) * width / STRIPS];
                    let hash = cell.iter().fold(14695981039346656037u64, |h, p| (h ^ *p as u64).wrapping_mul(1099511628211));
                    *out = (hash, cell.iter().all(|p| *p == cell[0]));
                }
            }
        });
        let (cells, mut flat): (Vec<u64>, Vec<bool>) = hashed.into_iter().unzip();
        for i in STRIPS..cells.len() { flat[i] |= cells[i] == cells[i - STRIPS]; }
        Frame { pixels, width, height, cells, flat }
    }
    pub fn same_as(&self, other: &Frame) -> bool { self.height == other.height && self.cells == other.cells }
}

pub struct Stitcher {
    rows: Vec<u32>, // la page assemblée, ligne après ligne
    last: Frame,
    height: usize,
    moving: usize,
}

impl Stitcher {
    pub fn new(first: Frame) -> Stitcher { Stitcher { rows: first.pixels.clone(), height: first.height, moving: 0, last: first } }
    /// Hauteur de ce qui a défilé la dernière fois : moins que l'image quand la zone déborde de la fenêtre.
    pub fn moving(&self) -> usize { self.moving }
    /// Hauteur assemblée jusqu'ici.
    pub fn height(&self) -> usize { self.height }
    pub fn is_full(&self) -> bool { self.height >= MAX_HEIGHT }

    /// Lignes ajoutées ; 0 si rien n'a bougé ; négatif si la page est remontée d'autant ; `None` si la suite est introuvable, par exemple après un défilement trop grand. Seules des lignes ajoutées changent l'assemblage.
    pub fn add(&mut self, next: Frame) -> Option<i32> {
        if (next.width, next.height) != (self.last.width, self.last.height) { return None; }
        let (found, moving) = measure(&self.last, &next);
        let Some(shift) = found else { return measure(&next, &self.last).0.filter(|above| *above > 0).map(|above| -(above as i32)) };
        if shift == 0 { return Some(0); }
        self.moving = moving;
        // Le bas de l'image d'avant est repris dans celle-ci, au-delà de son pied fixe : une barre des tâches qui change ou un bouton flottant ne restent ainsi qu'au bout de la page.
        // Pas plus haut que le milieu : l'en-tête fixe et ce que la souris survole n'y sont pas.
        let h = next.height;
        let from = (h - footer(&self.last, &next, shift) - shift).min((h / 2).max((h - h / 8).saturating_sub(shift)));
        self.rows.truncate((self.height + shift + from - h) * next.width);
        self.rows.extend_from_slice(&next.pixels[from * next.width..]);
        self.height += shift;
        self.last = next;
        Some(shift as i32)
    }

    pub fn result(&self) -> Bitmap { Bitmap::from_pixels(&self.rows, self.last.width as i32) }
}

/// Déplacement vers le haut du contenu entre deux images de même taille.
pub fn shift(a: &Frame, b: &Frame) -> Option<usize> { measure(a, b).0 }

/// Le déplacement, et la hauteur de ce qui a bougé. Seules comptent les cellules qui ont changé : ce qui est fixe, en-tête ou menu, ne vote pas.
fn measure(a: &Frame, b: &Frame) -> (Option<usize>, usize) {
    let height = a.height;
    let mut moved = vec![]; // (rangée, cellule), rangées dans l'ordre
    let mut rich = 0;
    for i in 0..b.cells.len() {
        if b.flat[i] { continue; }
        rich += 1;
        if b.cells[i] != a.cells[i] { moved.push((i / STRIPS, i)); }
    }
    // Bas resté en place : ce qui en sort n'y était pas visible, et ne dit rien du déplacement.
    let foot = (0..height).take_while(|n| same(a, height - 1 - n, b, height - 1 - n)).count();
    let moving = moved.last().map_or(0, |l| l.0 - moved[0].0 + 1);
    let still = moved.len() <= rich / 50; // un curseur qui clignote
    let mut scores = vec![(0usize, 0usize); height]; // (retrouvées, vues) par déplacement
    let end = (height - height / 12).clamp(1.min(height), height);
    by_bands(&mut scores[1.min(height)..end], 1, |first, part| {
        for (d, score) in (first + 1..).zip(part) {
            for &(row, cell) in &moved {
                if row + d >= height - foot { break; }
                score.1 += 1;
                if a.cells[cell + d * STRIPS] == b.cells[cell] { score.0 += 1; }
            }
        }
    });
    // Le plus de cellules retrouvées ; à égalité, sur un motif répété, le plus petit déplacement.
    // Un raccord presque parfait passe avant : sur des lignes qui se ressemblent, un faux raccord aux deux tiers juste recouvre plus de lignes que le vrai.
    // S'il ne recouvre pas la moitié de l'image, il lui faut plus de preuves : deux lignes d'un tableau se ressemblent par hasard.
    // ponytail: deux tiers laissent passer une page en partie animée, mais aussi deux vues éloignées d'un tableau où une seule colonne change ; il faudrait comparer au chemin attendu de la molette.
    let half = height / 2;
    let mut best = 0;
    let fits = |d: usize, best: usize, share: usize, least: usize| scores[d].0 >= least && scores[d].0 > scores[best].0 && scores[d].0 * 100 >= scores[d].1 * share;
    for d in 1..height { if fits(d, best, 90, if d > half { 40 } else { 12 }) { best = d; } }
    if best == 0 { for d in 1..=half.min(height.saturating_sub(1)) { if fits(d, best, 66, 12) { best = d; } } }
    ((best > 0 || still).then_some(best), moving)
}

/// Lignes du bas restées en place : un pied de page fixe. Un blanc qui a aussi défilé n'en fait pas partie.
fn footer(a: &Frame, b: &Frame, shift: usize) -> usize {
    let height = a.height;
    let mut rows = (0..height).take_while(|n| same(a, height - 1 - n, b, height - 1 - n)).count();
    while rows > 0 && height.checked_sub(rows + shift).is_some_and(|above| same(a, height - rows, b, above)) { rows -= 1; }
    rows
}

/// La dernière colonne, celle de la barre de défilement, ne compte pas.
fn same(a: &Frame, row: usize, b: &Frame, other: usize) -> bool { a.cells[row * STRIPS..][..STRIPS - 1] == b.cells[other * STRIPS..][..STRIPS - 1] }
