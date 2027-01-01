//! Fichier vidéo en cours d'écriture : H.264, ou un autre codec pour un export, dans un MP4 fragmenté, lisible même après un arrêt brutal.
use super::gst::{self, AAC, BOTH, Chain, damaged, encoders, first};
use crate::{lost::{Track, VideoFiles}, options::{EncoderChoice, VideoCoding, VideoFormat}, rules, sound_track::RATE};
use crow_core::log;
use std::{collections::HashMap, ffi::CString, fs::File, io, os::unix::ffi::OsStrExt, path::Path, sync::{LazyLock, Mutex, PoisonError}, thread};

const FRAMES: u64 = 8; // en attente de l'encodeur, au plus
const NO_LIMIT: &str = "queue max-size-buffers=0 max-size-bytes=0 max-size-time=0";

/// Format des images données : telles que dessinées, ou telles que décodées.
#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Pixels { Bgrx, I420 }

/// `width` et `height` sont pairs. `fragmented` : lisible même après un arrêt brutal ; inutile si l'original existe encore.
pub struct Shape { pub width: i32, pub height: i32, pub fps: i32, pub coding: VideoCoding, pub sound: bool, pub fragmented: bool, pub pixels: Pixels }

pub struct VideoFile {
    chain: Chain,
    fps: i32, // 0 : le son seul
    size: u64,
    /// Échantillons de silence que l'encodeur ajoute au début, mesurés.
    late: i64,
    sound: bool,
    hardware: bool,
    _mine: Option<File>, // verrouillé : une vidéo en cours n'est pas une vidéo interrompue
}

impl VideoFile {
    /// Avec l'encodeur de la carte graphique s'il est demandé et qu'il marche, sinon avec le processeur. En échec, `Unsupported`, s'il n'y en a aucun de ce genre.
    pub fn open(path: &Path, shape: &Shape, choice: EncoderChoice) -> io::Result<VideoFile> {
        let none = || io::Error::new(io::ErrorKind::Unsupported, "Aucun encodeur.");
        rules::open_encoder(choice, |hardware| {
            let encoder = if hardware { fastest(shape.width, shape.height, &shape.coding) } else { first(encoders(shape.coding.format).software) };
            VideoFile::new(path, shape, encoder.ok_or_else(none)?, hardware).map(|f| (f, hardware))
        }).map(|(file, _)| file)
    }

    fn new(path: &Path, s: &Shape, encoder: &str, hardware: bool) -> io::Result<VideoFile> {
        let (w, h, fps, raw) = (s.width, s.height, s.fps, s.pixels == Pixels::I420);
        let chain = Chain::new(&format!(
            "appsrc name=video format=time max-bytes=0 caps=\"video/x-raw,format={},width={w},height={h},framerate={fps}/1{}\" \
             ! videoconvert n-threads=4 ! video/x-raw,format={},colorimetry=bt709 \
             ! {encoder} {} ! {} ! {NO_LIMIT} ! mp4mux name=mux {} ! filesink name=file {} {}",
            if raw { "I420" } else { "BGRx" }, if raw { ",colorimetry=bt709" } else { "" }, if hardware { "NV12" } else { "I420" },
            options(encoder, &s.coding, 2 * fps, w as i64 * h as i64 * fps as i64), encoders(s.coding.format).parser,
            if s.fragmented { "fragment-duration=500" } else { "" }, if s.fragmented { "buffer-mode=unbuffered" } else { "" },
            if s.sound { format!("{} ! {NO_LIMIT} ! mux.", sound_part(s.coding.sound_rate)) } else { String::new() },
        ))?;
        let mine = if s.fragmented { let f = File::create(path)?; f.try_lock()?; Some(f) } else { None };
        let size = w as u64 * h as u64 * if raw { 3 } else { 8 } / 2;
        VideoFile { chain, fps, size, late: late(), sound: s.sound, hardware, _mine: mine }.to(path)
    }

    /// Le son seul, en M4A.
    pub fn sound_only(path: &Path, rate: i32) -> io::Result<VideoFile> {
        let chain = Chain::new(&format!("{} ! mp4mux ! filesink name=file", sound_part(rate)))?;
        VideoFile { chain, fps: 0, size: 0, late: late(), sound: true, hardware: false, _mine: None }.to(path)
    }

    fn to(mut self, path: &Path) -> io::Result<VideoFile> { self.chain = self.chain.file("file", path)?.playing()?; Ok(self) }

    pub fn hardware(&self) -> bool { self.hardware }

    /// Faux si trop d'images attendent déjà l'encodeur : celle-ci est à abandonner. En échec avec l'erreur qui l'a arrêté.
    pub fn takes(&self) -> io::Result<bool> { self.chain.check()?; Ok(self.chain.waiting("video") <= self.size * (FRAMES - 1)) }

    /// `index` : rang dans la vidéo ; un rang sauté prolonge l'image d'avant. `count` : nombre de rangs qu'elle couvre.
    pub fn write(&self, pixels: &[u8], index: i64, count: i64) -> io::Result<()> {
        let at = |index: i64| index * 1_000_000_000 / self.fps as i64;
        self.chain.push("video", pixels, at(index), at(index + count) - at(index))
    }

    /// `mix` : gauche et droite alternées ; ce qui dépasse 1 est écrêté. `from` : rang du premier échantillon dans la vidéo. Les blocs se suivent sans trou.
    pub fn write_sound(&self, mix: &[f32], from: i64) -> io::Result<()> {
        // Ces premiers instants sont donnés en moins : le reste tombe juste, dans tous les lecteurs.
        let skip = (self.late - from).clamp(0, mix.len() as i64 / 2);
        let kept = &mix[skip as usize * 2..];
        if kept.is_empty() { return Ok(()); }
        let bytes: Vec<u8> = kept.iter().flat_map(|s| s.clamp(-1.0, 1.0).to_le_bytes()).collect();
        let at = |rank: i64| rank * 1_000_000_000 / RATE as i64;
        let from = from + skip - self.late;
        self.chain.push("sound", &bytes, at(from), at(from + kept.len() as i64 / 2) - at(from))
    }

    /// Attend la fin de l'encodage et ferme le fichier.
    pub fn finish(&self) -> io::Result<()> {
        if self.fps > 0 { self.chain.end("video"); }
        if self.sound { self.chain.end("sound"); }
        self.chain.ended(None).map(|_| ())
    }
}

fn late() -> i64 { if first(&AAC) == Some("voaacenc") { 1600 } else { 1024 } }

fn sound_part(rate: i32) -> String {
    format!("appsrc name=sound format=time max-bytes=0 caps=\"audio/x-raw,format=F32LE,layout=interleaved,rate={RATE},channels=2\" ! audioconvert ! {} bitrate={rate}000 ! aacparse", first(&AAC).unwrap_or(AAC[0]))
}

/// Sans images B, qui retardent la vidéo ; une image complète toutes les deux secondes.
fn options(encoder: &str, coding: &VideoCoding, key: i32, pixels: i64) -> String {
    let (fixed, q) = (coding.quality.is_some(), coding.quantizer());
    let kilobits = (coding.bits / 1000).clamp(1, 100_000); // le plus qu'acceptent x265 et SVT-AV1
    let wide = |most: i32| q * most / 51; // l'échelle de l'AV1 va plus loin que celle de H.264
    let or = |rate: String, quality: String| if fixed { quality } else { rate };
    match encoder {
        // Au-delà du 1080p à 60 images, le processeur ne suivrait pas ; chaque fil garde ses images, 1 Go sur un processeur à 32 cœurs.
        "x264enc" => format!("threads={} {} bitrate={kilobits} key-int-max={key} bframes=0 speed-preset={}", thread::available_parallelism().map_or(1, |n| n.get()).min(8), or(String::new(), format!("pass=qual quantizer={q}")), if pixels > 150_000_000 { "ultrafast" } else { "veryfast" }),
        "openh264enc" => format!("gop-size={key} complexity=low {}", or(format!("bitrate={} rate-control=bitrate", coding.bits), format!("rate-control=off qp-min={q} qp-max={q}"))),
        "nvh264enc" | "nvh265enc" | "nvav1enc" => format!("{} gop-size={key} {}", or(format!("bitrate={kilobits}"), format!("rc-mode=constqp qp-const={q}")), if encoder == "nvav1enc" { "" } else { "bframes=0" }),
        "x265enc" => format!("bitrate={kilobits} key-int-max={key} speed-preset=veryfast option-string=\"bframes=0{}\"", or(String::new(), format!(":crf={q}"))),
        "svtav1enc" => format!("preset=10 intra-period-length={} {}", key - 1, or(format!("target-bitrate={kilobits}"), format!("crf={}", wide(63)))), // compte les images entre deux images complètes
        "av1enc" => format!("cpu-used=8 row-mt=true keyframe-max-dist={key} target-bitrate={kilobits} {}", or(String::new(), format!("end-usage=q min-quantizer={0} max-quantizer={0}", wide(63)))),
        _ => {
            let q = if coding.format == VideoFormat::Av1 { wide(255) } else { q };
            format!("{} key-int-max={key} {}", or(format!("bitrate={kilobits}"), format!("rate-control=cqp qpi={q} qpp={q}")), if encoder == "vaav1enc" { "" } else { "b-frames=0" })
        }
    }
}

/// À demander d'avance, pendant le compte à rebours : essayer l'encodeur de la carte graphique prend une ou deux secondes la première fois.
pub fn warm_up(width: i32, height: i32) { fastest(width, height, &VideoCoding { format: VideoFormat::H264, bits: 1_000_000, quality: None, sound_rate: 192 }); }

/// L'encodeur de la carte graphique pour cette taille.
fn fastest(width: i32, height: i32, coding: &VideoCoding) -> Option<&'static str> {
    encoders(coding.format).hardware.iter().copied().find(|e| {
        let options = if coding.quality.is_none() { String::new() } else { options(e, &VideoCoding { quality: Some(75), ..*coding }, 60, 0) }; // certains pilotes ne connaissent que le débit
        works(e, options, width, height)
    })
}

/// Un encodeur installé n'a pas toujours sa carte, ou refuse cette taille : il encode d'abord quelques images, nulle part.
fn works(encoder: &'static str, options: String, width: i32, height: i32) -> bool {
    type Tried = HashMap<(&'static str, String, i32, i32), bool>;
    static TRIED: LazyLock<Mutex<Tried>> = LazyLock::new(Mutex::default);
    if first(&[encoder]).is_none() { return false; }
    let mut tried = TRIED.lock().unwrap_or_else(PoisonError::into_inner);
    *tried.entry((encoder, options, width, height)).or_insert_with_key(|(_, options, ..)| {
        let test = || Chain::new(&format!("videotestsrc num-buffers=3 ! video/x-raw,format=NV12,width={width},height={height},framerate=30/1 ! {encoder} {options} ! fakesink"))?.playing()?.ended(Some(3_000_000_000));
        test().inspect_err(|e| log::error("Encodeur écarté", e)).unwrap_or(false)
    })
}

/// Ce que GStreamer sait faire d'un fichier vidéo.
pub struct Files;

impl VideoFiles for Files {
    fn free(&self, folder: &Path) -> u64 {
        // struct statvfs, en 64 bits : taille d'un bloc en deuxième, blocs libres pour l'utilisateur en cinquième.
        unsafe extern "C" { fn statvfs(path: *const std::ffi::c_char, to: *mut [u64; 16]) -> i32; }
        let (Ok(path), mut about) = (CString::new(folder.as_os_str().as_bytes()), [0; 16]) else { return u64::MAX };
        if unsafe { statvfs(path.as_ptr(), &mut about) } == 0 { about[1].saturating_mul(about[4]) } else { u64::MAX }
    }

    fn remux(&self, from: &Path, to: &Path) -> io::Result<()> {
        let sound = self.measure(from)?.len() > 1;
        let chain = Chain::new(&format!("filesrc name=from ! qtdemux name=d {BOTH} d.video_0 ! both.sink_0 both.src_0 ! h264parse ! mp4mux name=mux ! filesink name=to {}",
            if sound { "d.audio_0 ! both.sink_1 both.src_1 ! aacparse ! mux." } else { "" }))?;
        chain.file("from", from)?.file("to", to)?.playing()?.ended(None).map(|_| ())
    }

    fn measure(&self, path: &Path) -> io::Result<Vec<Track>> {
        let of = |all: &[(i64, i64)]| Track { count: all.len() as u64, end: all.iter().map(|(at, long)| at + long).max().unwrap_or(0) / 100 };
        let (video, sound) = (times(path, "video_0")?, times(path, "audio_0")?);
        if video.is_empty() { return Err(damaged("Vidéo sans image.")); }
        Ok(if sound.is_empty() { vec![of(&video)] } else { vec![of(&video), of(&sound)] })
    }
}

/// Heure et durée de chaque échantillon d'une piste, en nanosecondes ; vide si elle manque.
pub(super) fn times(path: &Path, track: &str) -> io::Result<Vec<(i64, i64)>> {
    // Une chaîne par piste : reliées à la même, celle qui manquerait ferait attendre l'autre sans fin.
    let chain = Chain::new(&format!("filesrc name=file ! qtdemux name=d d.{track} ! appsink name=out sync=false max-buffers=64"))?.file("file", path)?.playing()?;
    let mut all = vec![];
    loop {
        match chain.next("out") {
            Ok(Some(s)) => all.push((s.time().max(0), s.duration().max(0))),
            Err(e) if e.kind() != io::ErrorKind::InvalidData || track == "video_0" && all.is_empty() => return Err(e),
            _ => return Ok(all), // la fin, pas de son, ou une fin coupée
        }
    }
}

pub use gst::missing;
