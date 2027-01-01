//! Ce que l'export décide, sans lire ni écrire de vidéo lui-même : l'encodeur est reçu en paramètre.
use crate::{cut::{FrameRange, VideoCut, frames}, lost, options::{EncoderChoice, LEAST_BITS, RateMode, VideoCoding, VideoExportOptions, VideoFormat}, sound_track::RATE};
pub use crow_core::video::VideoInfo;
use crow_core::Guid;
use std::{collections::HashMap, fs, io, path::{Path, PathBuf}, sync::{Arc, LazyLock, Mutex, OnceLock}};

/// Léger, normal ou grand : largeur et images par seconde.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum GifSize { Small, Normal, Large }

impl GifSize {
    /// Largeur et images par seconde.
    pub const fn of(self) -> (i32, i32) { match self { GifSize::Small => (480, 10), GifSize::Normal => (800, 10), GifSize::Large => (1200, 15) } }
}

/// 5 ms : un son coupé net claque.
pub const FADE: i64 = (RATE / 200) as i64;
/// En kbit/s, le plus que propose l'encodeur AAC.
pub const MOST_SOUND: i32 = if cfg!(windows) { 192 } else { 256 };

/// Les deux premiers se disent à l'utilisateur.
#[derive(Debug)]
pub enum ExportError {
    /// Taille trop petite pour cette durée.
    TooSmall,
    /// L'encodeur ne descend pas si bas : conseiller une image plus petite.
    TooLow,
    /// Encodeur, disque, ou annulation (`ErrorKind::Interrupted`).
    Failed(io::Error),
}

impl From<io::Error> for ExportError { fn from(e: io::Error) -> Self { ExportError::Failed(e) } }

/// Ce que l'encodeur reçoit pour ces réglages et ce débit.
pub fn coding(options: &VideoExportOptions, bits: u32) -> VideoCoding {
    VideoCoding { format: options.format, bits, quality: (options.mode == RateMode::Quality).then_some(options.quality), sound_rate: options.sound_rate.min(MOST_SOUND) }
}

/// Écrit la vidéo découpée selon ces réglages ; `make(fichier, débit)` fait le fichier, l'original n'étant que lu.
pub fn export(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions, mut make: impl FnMut(&Path, u32) -> io::Result<()>) -> Result<(), ExportError> {
    write(path, |temporary| {
        let size = fitting(video, cut, options, |bits| {
            remove_if_there(temporary)?;
            make(temporary, bits)?;
            Ok(fs::metadata(temporary)?.len())
        })?;
        if options.has_limit() && size as f64 > options.megabytes * 1e6 { return Err(ExportError::TooLow); }
        Ok(())
    })
}

/// Écrit au débit prévu, puis plus bas, trois fois au plus, tant que le fichier dépasse la taille voulue : elle passe avant le temps.
fn fitting(video: &VideoInfo, cut: &VideoCut, options: &VideoExportOptions, mut write: impl FnMut(u32) -> io::Result<u64>) -> Result<u64, ExportError> {
    let mut bits = if options.is_film() { options.bits(video, cut.kept_frames()).ok_or(ExportError::TooSmall)? } else { 0 };
    let mut size = write(bits)?;
    let sound = if options.has_sound(video) { video.seconds_of(cut.kept_frames()) * options.sound_rate as f64 * 125.0 } else { 0.0 };
    let most = options.megabytes * 1e6;
    for _ in 0..3 {
        if !(options.has_limit() && size as f64 > most && bits > LEAST_BITS) { break; }
        bits = (bits as f64 * (0.95 * most - sound) / (size as f64 - sound).max(1.0)).clamp(LEAST_BITS as f64, bits as f64) as u32; // le son, lui, ne baisse pas
        size = write(bits)?;
    }
    Ok(size)
}

/// Taille probable du fichier, d'après de vrais extraits : aucun calcul ne dit ce que pèse une image avant de l'avoir encodée.
/// `make(découpe, fichier, débit)` écrit dans `folder`, le dossier provisoire.
pub fn estimate(video: &VideoInfo, cut: &VideoCut, options: &VideoExportOptions, folder: &Path, mut make: impl FnMut(&VideoCut, &Path, u32) -> io::Result<()>) -> Result<u64, ExportError> {
    if options.format == VideoFormat::Sound { return Ok((video.seconds_of(cut.kept_frames()) * options.sound_rate.min(MOST_SOUND) as f64 * 125.0) as u64); }
    fitting(video, cut, options, |bits| {
        let mut size = |part: &VideoCut| -> io::Result<u64> {
            let path = folder.join(format!("crow-{}{}", Guid::new(), options.extension()));
            let made = make(part, &path, bits).and_then(|()| Ok(fs::metadata(&path)?.len()));
            remove_if_there(&path)?;
            made
        };
        let extracts = extracts(cut, video.fps);
        if extracts.len() == 1 { return size(cut); }
        let seen: i32 = extracts.iter().map(VideoCut::kept_frames).sum();
        if options.is_film() {
            let only = gaps(&extracts).into_iter().fold(VideoCut::new(cut.frames()), |c, g| c.remove(g));
            return Ok(size(&only)? * cut.kept_frames() as u64 / seen as u64);
        }
        // Un GIF n'écrit que sa première image en entier : elle ne compte qu'une fois.
        let first = extracts.iter().map(|e| size(&e.move_end(e.span().from + 1))).collect::<io::Result<Vec<_>>>()?;
        let mut rest = 0;
        for (e, f) in extracts.iter().zip(&first) { rest += size(e)?.saturating_sub(*f); }
        Ok(first[0] + rest * cut.kept_frames() as u64 / seen as u64)
    })
}

/// Le début, le milieu et la fin, deux secondes chacun : une image complète toutes les deux secondes, comme dans le fichier entier. Une vidéo courte est prise en entier.
pub fn extracts(cut: &VideoCut, fps: i32) -> Vec<VideoCut> {
    let (part, kept) = (2 * fps, cut.kept_frames());
    if kept <= 4 * part { return vec![cut.clone()]; }
    let at = |mut rank: i32| {
        for r in cut.kept() {
            if rank < r.count() { return r.from + rank; }
            rank -= r.count();
        }
        cut.span().to
    };
    [0, (kept - part) / 2, kept - part].map(|from| cut.remove(frames(0, at(from))).remove(frames(at(from + part - 1) + 1, cut.frames()))).to_vec()
}

/// Ce qu'aucun extrait ne garde.
fn gaps(extracts: &[VideoCut]) -> Vec<FrameRange> {
    let (mut all, mut from) = (vec![], 0);
    for r in extracts.iter().flat_map(VideoCut::kept) {
        if r.from > from { all.push(frames(from, r.from)); }
        from = r.to;
    }
    if from < extracts[0].frames() { all.push(frames(from, extracts[0].frames())); }
    all
}

type Tried = Mutex<HashMap<(VideoFormat, bool), Arc<OnceLock<bool>>>>;

/// Vrai si cet encodeur a su écrire quelques images : un encodeur annoncé n'a pas toujours sa carte. `try_it` n'est appelé que la première fois.
pub fn works(format: VideoFormat, hardware: bool, try_it: impl FnOnce() -> bool) -> bool {
    static TRIED: LazyLock<Tried> = LazyLock::new(Tried::default);
    let once = TRIED.lock().unwrap().entry((format, hardware)).or_default().clone();
    *once.get_or_init(try_it)
}

/// Avec `Auto`, l'encodeur de la carte graphique d'abord, puis celui du système. Exigée et absente, c'est une erreur.
pub fn open_encoder<T>(choice: EncoderChoice, mut open: impl FnMut(bool) -> io::Result<(T, bool)>) -> io::Result<(T, bool)> {
    if choice != EncoderChoice::Software {
        match open(true) {
            Ok((file, hardware)) if hardware || choice == EncoderChoice::Auto => return Ok((file, hardware)),
            Ok(_) => return Err(io::Error::new(io::ErrorKind::Unsupported, "Aucun encodeur de carte graphique.")),
            Err(e) if choice != EncoderChoice::Auto || e.kind() == io::ErrorKind::Interrupted || lost::is_full(&e) => return Err(e), // arrêté, ou disque plein : l'autre encodeur n'y changerait rien
            Err(_) => {} // repli logiciel : c'est à `open` de le noter au journal
        }
    }
    open(false)
}

/// Le nom final n'apparaît qu'une fois le fichier complet.
fn write(path: &Path, make: impl FnOnce(&Path) -> Result<(), ExportError>) -> Result<(), ExportError> {
    let mut temporary = path.as_os_str().to_owned();
    temporary.push(".tmp.");
    temporary.push(path.extension().unwrap_or_default());
    let temporary = PathBuf::from(temporary);
    let done = make(&temporary).and_then(|()| Ok(lost::move_new(&temporary, path)?));
    if done.is_err() { let _ = fs::remove_file(&temporary); }
    done
}

fn remove_if_there(path: &Path) -> io::Result<()> {
    match fs::remove_file(path) { Err(e) if e.kind() != io::ErrorKind::NotFound => Err(e), _ => Ok(()) }
}

/// Nombre d'images de cadence `fps` que couvre, à partir du rang `next`, une image qui dure jusqu'au rang `until` de l'original découpé.
pub fn covered(next: i32, until: i32, video_fps: i32, fps: i32) -> i32 {
    let mut n = next;
    while (n as i64) * (video_fps as i64) / (fps as i64) < until as i64 { n += 1; }
    n - next
}

/// Rangs, dans la vidéo découpée, d'une image décodée : elle dure du rang `since` à celui de la suivante, `rank`. `before` : images gardées avant ce passage.
pub fn ranks(before: i32, range: FrameRange, since: i32, rank: i32) -> Option<FrameRange> {
    let (from, to) = (since.max(range.from), rank.min(range.to));
    (from < to).then(|| frames(before + from - range.from, before + to - range.from))
}

/// Le fichier annonce la taille de ses images NV12 : la croire ferait lire au-delà de celle qu'il contient.
pub fn picture_fits(length: i64, pitch: i32, rows: i32, width: i32, height: i32) -> bool {
    pitch >= width && rows >= height && length >= (rows as i64 + height as i64 / 2 - 1) * pitch as i64 + width as i64
}

/// Un pixel BGRA (0xAARRGGBB), depuis le BT.709 de 16 à 235 qu'écrit CROW.
pub fn bgra_from_nv12(y: u8, u: u8, v: u8) -> u32 {
    let byte = |n: i32| ((n + 32768) >> 16).clamp(0, 255) as u32;
    let (l, u, v) = ((y as i32 - 16) * 76309, u as i32 - 128, v as i32 - 128);
    0xFF00_0000 | byte(l + 117489 * v) << 16 | byte(l - 13975 * u - 34925 * v) << 8 | byte(l + 138438 * u)
}

/// Son gardé, bout à bout, en morceaux de gauche et droite alternées d'une seconde au plus. Ce qui manque est en silence : il finit avec l'image.
/// `read(depuis)` donne les blocs de l'original depuis cet échantillon, ou un peu avant, chacun avec le rang de son premier.
pub fn kept_sound<I: Iterator<Item = io::Result<(i64, Vec<f32>)>>, R: FnMut(i64) -> I>(video: &VideoInfo, cut: &VideoCut, read: R) -> KeptSound<I, R> {
    KeptSound { fps: video.fps as i64, frames: video.frames, ranges: cut.kept().into_iter(), read, passage: None }
}

pub struct KeptSound<I, R> {
    fps: i64,
    frames: i32,
    ranges: std::vec::IntoIter<FrameRange>,
    read: R,
    passage: Option<Passage<I>>,
}

struct Passage<I> {
    range: FrameRange,
    from: i64,
    to: i64,
    at: i64,
    blocks: Option<I>,
    pending: Option<(i64, Vec<f32>)>, // bloc qui attend la fin d'un trou
}

impl<I: Iterator<Item = io::Result<(i64, Vec<f32>)>>, R: FnMut(i64) -> I> Iterator for KeptSound<I, R> {
    type Item = io::Result<Vec<f32>>;

    fn next(&mut self) -> Option<Self::Item> {
        let rate = RATE as i64;
        let silence = |at: &mut i64, until: i64| {
            let n = (until - *at).min(rate);
            *at += n;
            vec![0.0; n as usize * 2]
        };
        loop {
            let Some(p) = &mut self.passage else {
                let range = self.ranges.next()?;
                let (from, to) = (range.from as i64 * rate / self.fps, range.to as i64 * rate / self.fps);
                let blocks = (self.read)((from - rate / 10).max(0)); // un bloc d'AAC s'appuie sur le précédent
                self.passage = Some(Passage { range, from, to, at: from, blocks: Some(blocks), pending: None });
                continue;
            };
            let Some(blocks) = &mut p.blocks else {
                if p.at < p.to { return Some(Ok(silence(&mut p.at, p.to))); }
                self.passage = None;
                continue;
            };
            let (start, data) = match p.pending.take().map(Ok).or_else(|| blocks.next()) {
                Some(Ok(block)) => block,
                Some(Err(e)) => return Some(Err(e)),
                None => { p.blocks = None; continue; }
            };
            if start > p.at && p.at < p.to {
                let piece = silence(&mut p.at, start.min(p.to));
                p.pending = Some((start, data));
                return Some(Ok(piece));
            }
            let length = (data.len() / 2) as i64;
            let skip = (p.at - start).min(length);
            let take = (length - skip).min(p.to - p.at);
            let mut piece = None;
            if take > 0 {
                let mut samples = data[skip as usize * 2..(skip + take) as usize * 2].to_vec();
                for (i, pair) in samples.as_chunks_mut::<2>().0.iter_mut().enumerate() {
                    let at = p.at + i as i64;
                    let up = if p.range.from == 0 { 1.0 } else { ((at - p.from) as f32 + 1.0).min(FADE as f32) / FADE as f32 };
                    let down = if p.range.to == self.frames { 1.0 } else { ((p.to - at) as f32).min(FADE as f32) / FADE as f32 };
                    let level = up.min(down);
                    pair[0] *= level;
                    pair[1] *= level;
                }
                p.at += take;
                piece = Some(samples);
            }
            if p.at >= p.to { p.blocks = None; }
            if let Some(piece) = piece { return Some(Ok(piece)); }
        }
    }
}
