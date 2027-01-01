//! Déroulé d'un enregistrement, commun à Windows et à Linux : l'horloge, le son, la place sur le disque et la fin du fichier.
//! Chaque version fournit `film`, qui capte et encode les images.
use crate::{TICKS_PER_SECOND, clock::RecordClock, lost::{self, VideoFiles}, sound_track::{RATE, SoundState}, webcam::Webcam};
use crow_core::PixelRect;
use std::{fs, io, path::{Path, PathBuf}, sync::{Arc, Condvar, Mutex, mpsc}, thread, time::Duration};

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct RecordTarget {
    /// En pixels du bureau ; pour une fenêtre, sa place au départ.
    pub zone: PixelRect,
    /// Fenêtre à suivre, même déplacée ou recouverte ; `None` pour une zone.
    pub window: Option<isize>,
}

/// Ce qui a mis fin à la vidéo. Dans tous les cas, ce qui précède est gardé.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum RecordingEnd { #[default] Normal, DiskFull, Failed }

#[derive(Clone, Debug, PartialEq)]
pub struct Recording {
    /// Le fichier .part.mp4 si sa remise en état attend le prochain démarrage.
    pub path: PathBuf,
    pub length: i64,
    pub frames: u64,
    /// Images perdues, l'encodeur étant en retard ; la précédente est alors prolongée.
    pub dropped: u64,
    pub hardware: bool,
    /// Faux si la copie finale a échoué : la vidéo est lisible, mais sa durée est mal annoncée.
    pub ordinary: bool,
    /// Un son demandé manquait à la fin : jamais trouvé, ou débranché sans être remplacé.
    pub sound_lost: bool,
    pub end: RecordingEnd,
    /// Pourquoi la copie finale a échoué, pour le journal.
    pub copy_error: Option<io::ErrorKind>,
}

pub use crow_core::settings::VideoQuality;

#[derive(Clone, Debug, PartialEq)]
pub struct SoundInput {
    pub microphone: bool,
    /// Identifiant du système ; `None` pour le périphérique par défaut, suivi s'il change.
    pub device: Option<String>,
}

/// Ce que `film` rend : `finished` est faux si le fichier n'a pas été fermé.
#[derive(Clone, Copy, Debug)]
pub struct Filmed { pub frames: u64, pub dropped: u64, pub hardware: bool, pub finished: bool }

/// Attente des premières images et des sons avant de lancer l'horloge.
pub const FIRST_IMAGES: Duration = Duration::from_secs(1);
/// Le son est mixé après coup, pour attendre les blocs en retard.
pub const SOUND_DELAY: Duration = Duration::from_millis(200);

pub struct Recorder {
    path: PathBuf,
    fps: i32,
    now: fn() -> i64,
    clock: RecordClock,
    stop: (Mutex<bool>, Condvar),
    sounds: Mutex<Vec<Arc<SoundState>>>,
    hardware: Mutex<Option<bool>>,
    end: Mutex<RecordingEnd>,
    camera: Option<Arc<Webcam>>,
}

impl Recorder {
    /// `path` : fichier .mp4 final ; pendant l'enregistrement, la vidéo est à côté, en .part.mp4. `now` : l'heure qui date aussi le son.
    /// `camera` est fermée dès la dernière image : la copie finale peut être longue.
    pub fn new(path: PathBuf, fps: i32, now: fn() -> i64, camera: Option<Arc<Webcam>>) -> Arc<Recorder> {
        Arc::new(Recorder { path, fps, now, clock: RecordClock::default(), stop: Default::default(), sounds: Mutex::default(), hardware: Mutex::default(), end: Mutex::default(), camera })
    }

    pub fn clock(&self) -> &RecordClock { &self.clock }
    pub fn fps(&self) -> i32 { self.fps }
    /// Durée filmée jusqu'ici, sans les pauses ; zéro tant que la première image n'est pas arrivée.
    pub fn elapsed(&self) -> i64 { self.clock.elapsed((self.now)()) }
    pub fn is_paused(&self) -> bool { self.clock.is_paused() }
    /// Ce qui se passe et s'entend pendant une pause n'est pas dans la vidéo (REC-03).
    pub fn pause(&self) { self.clock.pause((self.now)()); }
    pub fn resume(&self) { self.clock.resume((self.now)()); }

    pub fn stop(&self) {
        *self.stop.0.lock().unwrap() = true;
        self.stop.1.notify_all();
    }
    pub fn is_stopping(&self) -> bool { *self.stop.0.lock().unwrap() }
    /// Attend l'arrêt, au plus ce temps ; vrai s'il est demandé.
    pub fn wait_stop(&self, time: Duration) -> bool { *self.stop.1.wait_timeout_while(self.stop.0.lock().unwrap(), time, |s| !*s).unwrap().0 }

    /// Encodeur de la carte graphique ; `None` tant que le fichier n'est pas ouvert.
    pub fn hardware(&self) -> Option<bool> { *self.hardware.lock().unwrap() }
    /// Encore une fois si l'encodeur de la carte graphique refuse les premières images.
    pub fn set_hardware(&self, hardware: bool) { *self.hardware.lock().unwrap() = Some(hardware); }

    /// Les sources ouvertes par `film`, avant tout le reste : un micro met parfois une demi-seconde à s'ouvrir.
    pub fn set_sounds(&self, sounds: Vec<Arc<SoundState>>) { *self.sounds.lock().unwrap() = sounds; }
    pub fn sounds(&self) -> Vec<Arc<SoundState>> { self.sounds.lock().unwrap().clone() }
    /// Le son de l'ordinateur, ou le micro, est demandé mais introuvable en ce moment.
    pub fn is_missing(&self, microphone: bool) -> bool { self.sounds().iter().any(|s| s.microphone == microphone && s.missing()) }
    /// Le micro est ouvert mais n'entend rien. Le silence de l'ordinateur, lui, est normal.
    pub fn is_microphone_mute(&self) -> bool { self.sounds().iter().any(|s| s.microphone && s.mute()) }

    /// Rang jusqu'où écrire le son pendant qu'on filme.
    pub fn sound_due(&self) -> i64 { (self.elapsed() - SOUND_DELAY.as_nanos() as i64 / 100) * RATE as i64 / TICKS_PER_SECOND }
    /// Temps qui reste avant l'image de ce rang.
    pub fn frame_due(&self, index: u64) -> Duration {
        Duration::from_nanos((index as i64 * TICKS_PER_SECOND / self.fps as i64 - self.elapsed()).max(0) as u64 * 100)
    }

    /// L'écriture a échoué en cours de route : ce qui précède est gardé.
    pub fn cut(&self, e: &io::Error) {
        self.end_with(if lost::is_full(e) { RecordingEnd::DiskFull } else { RecordingEnd::Failed });
    }
    fn end_with(&self, end: RecordingEnd) {
        let mut now = self.end.lock().unwrap();
        if *now == RecordingEnd::Normal { *now = end; }
    }

    /// Filme puis met le fichier en place ; à appeler sur un fil à part. En échec si rien n'a pu être filmé.
    pub fn run(&self, files: &(impl VideoFiles + Sync), film: impl FnOnce(&Recorder, &Path) -> io::Result<Filmed>) -> io::Result<Recording> {
        let part = lost::part_of(&self.path);
        let done = self.record(files, &part, film);
        if done.is_err() && fs::metadata(&part).is_ok_and(|m| m.is_file() && m.len() == 0) { let _ = fs::remove_file(&part); }
        done
    }

    fn record(&self, files: &(impl VideoFiles + Sync), part: &Path, film: impl FnOnce(&Recorder, &Path) -> io::Result<Filmed>) -> io::Result<Recording> {
        let folder = self.path.parent().unwrap_or(Path::new("."));
        fs::create_dir_all(folder)?;
        if files.free(folder) < lost::RESERVE { return Err(lost::full()); }
        // À part : un disque lent à répondre ne doit pas faire perdre d'images.
        let filmed = thread::scope(|scope| {
            let (alive, over) = mpsc::channel::<()>();
            scope.spawn(move || {
                while over.recv_timeout(Duration::from_secs(1)) == Err(mpsc::RecvTimeoutError::Timeout) {
                    if !self.is_stopping() && files.free(folder) < lost::RESERVE {
                        *self.end.lock().unwrap() = RecordingEnd::DiskFull;
                        self.stop();
                    }
                }
            });
            let filmed = film(self, part);
            drop(alive);
            filmed
        });
        if let Some(camera) = &self.camera { camera.close(); }
        let Filmed { frames, dropped, hardware, finished } = filmed?;

        // MP4 ordinaire à la place du fragmenté. Si la copie échoue, l'original prend son nom ; mal fermé, sa durée serait absurde, et il attend d'être repris au prochain démarrage.
        let (kept, ordinary, copy_error) = match lost::settle(files, part, &self.path) {
            Ok(()) => (self.path.clone(), true, None),
            Err(e) if !finished => (part.to_path_buf(), false, Some(e.kind())),
            Err(e) => { lost::move_new(part, &self.path)?; (self.path.clone(), false, Some(e.kind())) }
        };
        let end = *self.end.lock().unwrap();
        let mut length = ((frames + dropped) as f64 / self.fps as f64 * TICKS_PER_SECOND as f64) as i64;
        if end == RecordingEnd::Failed && ordinary { length = lost::length(files, &kept)?; } // les dernières images n'ont pas toutes été écrites
        let sound_lost = self.sounds().iter().any(|s| s.missing());
        Ok(Recording { path: kept, length, frames, dropped, hardware, ordinary, sound_lost, end, copy_error })
    }
}

// Limites des encodeurs H.264, niveau 5.2 : en blocs de 16 × 16 pixels par image, et par seconde.
const MAX_SIDE: f64 = 4096.0;
const MAX_BLOCKS: i32 = 36_864;
const MAX_BLOCKS_PER_SECOND: i32 = 2_073_600;
const MIN_WIDTH: i32 = 160;
const MIN_HEIGHT: i32 = 96;

/// Taille de la vidéo : paire, réduite si l'encodeur ne la prend pas à cette cadence, agrandie par des bandes noires si elle est minuscule.
pub fn size_of(width: i32, height: i32, fps: i32) -> (i32, i32) {
    let (w, h) = ((width & !1) as f64, (height & !1) as f64);
    let most = MAX_BLOCKS.min(MAX_BLOCKS_PER_SECOND / fps);
    let mut scale = (MAX_SIDE / w).min(MAX_SIDE / h).min((most as f64 * 256.0 / (w * h)).sqrt()).min(1.0);
    loop {
        let even = |v: f64| v as i32 & !1;
        let (w, h) = (even(w * scale).max(MIN_WIDTH), even(h * scale).max(MIN_HEIGHT));
        if (w as u32).div_ceil(16) * (h as u32).div_ceil(16) <= most as u32 { return (w, h); }
        scale *= 0.998; // les blocs entamés comptent
    }
}

/// Rectangle dans l'image de la vidéo, en pixels, fractions comprises.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Place { pub x: f32, pub y: f32, pub width: f32, pub height: f32 }

/// Place d'une image dans la vidéo. Le contenu filmé y est centré, jamais agrandi ; un pixel impair est coupé plutôt que tout réduire.
pub fn place_in(content: PixelRect, place: PixelRect, width: i32, height: i32) -> Place {
    let (w, h) = ((content.width & !1).max(2), (content.height & !1).max(2));
    let scale = (width as f32 / w as f32).min(height as f32 / h as f32).min(1.0);
    let (left, top) = (((width as f32 - w as f32 * scale) / 2.0).floor(), ((height as f32 - h as f32 * scale) / 2.0).floor());
    Place { x: left + (place.x - content.x) as f32 * scale, y: top + (place.y - content.y) as f32 * scale, width: place.width as f32 * scale, height: place.height as f32 * scale }
}

/// De combien la vidéo réduit ce qui est filmé : les marques suivent.
pub fn reduction(content: PixelRect, width: i32, height: i32) -> f64 { (place_in(content, content, width, height).width / content.width as f32) as f64 }

/// Bits par seconde : texte net et défilement fluide en normal.
pub fn bitrate(width: i32, height: i32, fps: i32, quality: VideoQuality) -> u32 {
    let per_pixel = match quality { VideoQuality::Light => 0.05, VideoQuality::Normal => 0.1, VideoQuality::High => 0.2 };
    (width as f64 * height as f64 * fps as f64 * per_pixel).max(1_000_000.0) as u32
}
