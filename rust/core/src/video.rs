//! Réglages de l'export d'une vidéo (REC-12), et place de la webcam (OVL-05). Rien ici ne lit ni n'écrit de vidéo.
pub use crate::settings::{EncoderChoice, RateMode, VideoExportOptions, VideoFormat, WebcamCorner, WebcamLook, WebcamSize};
use crate::{PixelRect, geom::round};
use std::path::PathBuf;

/// Les heures des vidéos sont en unités de 100 ns, comme celles de Media Foundation.
pub const TICKS_PER_SECOND: i64 = 10_000_000;

/// En dessous, les encodeurs refusent ou l'image n'est plus lisible.
pub const LEAST_WIDTH: i32 = 160;
pub const LEAST_HEIGHT: i32 = 96;
pub const LEAST_BITS: u32 = 100_000;
const OVERHEAD: f64 = 0.97; // part de la taille voulue laissée à l'image et au son : le reste est la table du fichier

pub const HEIGHTS: [i32; 5] = [2160, 1440, 1080, 720, 480];
pub const RATES: [i32; 4] = [60, 30, 24, 15];
pub const GIF_RATES: [i32; 6] = [30, 25, 20, 15, 10, 5];
pub const SOUND_RATES: [i32; 4] = [96, 128, 192, 256];

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ExportPreset { Light, Web, Archive, ShortGif }

impl ExportPreset {
    pub const ALL: [ExportPreset; 4] = [ExportPreset::Light, ExportPreset::Web, ExportPreset::Archive, ExportPreset::ShortGif];
}

/// Ce que l'encodeur doit savoir, en plus de la taille et de la cadence.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct VideoCoding {
    pub format: VideoFormat,
    /// Par seconde, sans le son ; un simple repère quand la qualité est fixée.
    pub bits: u32,
    /// De 1 à 100 ; `None` : tenir le débit.
    pub quality: Option<i32>,
    /// En kbit/s.
    pub sound_rate: i32,
}

impl VideoCoding {
    /// Même qualité, sur l'échelle de 0 à 51 de H.264 et de HEVC : plus c'est bas, plus c'est fin.
    pub fn quantizer(&self) -> i32 { round(42.0 - 0.28 * self.quality.unwrap_or(75) as f64) as i32 }
}

impl VideoExportOptions {
    pub fn is_film(&self) -> bool { matches!(self.format, VideoFormat::H264 | VideoFormat::Hevc | VideoFormat::Av1) }
    pub fn has_limit(&self) -> bool { self.is_film() && self.mode == RateMode::Size }
    pub fn extension(&self) -> &'static str { match self.format { VideoFormat::Gif => ".gif", VideoFormat::Sound => ".m4a", _ => ".mp4" } }

    /// Le fichier des réglages se modifie à la main : ce qui n'a pas de sens est ramené dans les limites.
    pub fn sane(&self) -> Self {
        VideoExportOptions {
            quality: self.quality.clamp(1, 100), megabits: self.megabits.clamp(0.1, 500.0), megabytes: self.megabytes.clamp(0.1, 100_000.0),
            height: self.height.filter(|v| *v > 0), width: self.width.filter(|v| *v > 0), fps: self.fps.filter(|v| *v > 0),
            sound_rate: SOUND_RATES.into_iter().min_by_key(|r| (*r as i64 - self.sound_rate as i64).abs()).unwrap(),
            gif_width: self.gif_width.clamp(LEAST_WIDTH, 4096), gif_fps: self.gif_fps.clamp(1, 50),
            ..*self
        }
    }

    /// Taille écrite : paire, aux proportions d'origine, jamais agrandie.
    pub fn size_of(&self, video: &VideoInfo) -> (i32, i32) {
        let (w, h) = (video.width & !1, video.height & !1);
        if self.format == VideoFormat::Gif {
            let wide = self.gif_width.min(w);
            return (wide, (round(h as f64 * wide as f64 / w as f64) as i32).max(1));
        }
        let scale = match (self.height, self.width) { (Some(high), _) => high as f64 / h as f64, (None, Some(wide)) => wide as f64 / w as f64, _ => 1.0 };
        let scale = scale.max((LEAST_WIDTH as f64 / w as f64).max(LEAST_HEIGHT as f64 / h as f64)).min(1.0);
        let even = |length: i32| (round(length as f64 * scale / 2.0) as i32 * 2).max(2);
        (even(w), even(h))
    }

    /// Cadence écrite, jamais plus que l'original.
    pub fn fps_of(&self, video: &VideoInfo) -> i32 { video.fps.min(if self.format == VideoFormat::Gif { self.gif_fps } else { self.fps.unwrap_or(video.fps) }) }

    pub fn has_sound(&self, video: &VideoInfo) -> bool { video.has_sound && (self.format == VideoFormat::Sound || self.is_film() && self.sound) }

    /// Débit de l'image ; `None` si la taille voulue ne laisse presque rien pour ces images gardées.
    pub fn bits(&self, video: &VideoInfo, count: i32) -> Option<u32> {
        let (width, height) = self.size_of(video);
        // La qualité 75 vaut la qualité normale de l'enregistrement, et 100 la plus haute.
        let bits = match self.mode {
            RateMode::Quality => width as f64 * height as f64 * self.fps_of(video) as f64 * 0.2 * 2f64.powf((self.quality - 100) as f64 / 25.0) * if self.format == VideoFormat::H264 { 1.0 } else { 0.7 },
            RateMode::Bitrate => self.megabits * 1e6,
            RateMode::Size => self.megabytes * 8e6 * OVERHEAD / video.seconds_of(count).max(0.001) - if self.has_sound(video) { self.sound_rate as f64 * 1000.0 } else { 0.0 },
        };
        (self.mode != RateMode::Size || bits >= LEAST_BITS as f64).then(|| bits.clamp(LEAST_BITS as f64, 500_000_000.0) as u32)
    }

    /// Faux si ces réglages ne donneraient rien de cette vidéo.
    pub fn fits(&self, video: &VideoInfo, count: i32) -> bool {
        if self.is_film() { self.bits(video, count).is_some() } else { self.format == VideoFormat::Gif || video.has_sound }
    }

    /// L'image sera sans doute abîmée : bien moins que ce que demande un écran qui bouge peu.
    pub fn is_poor(&self, video: &VideoInfo, count: i32) -> bool {
        let (width, height) = self.size_of(video);
        self.is_film() && self.mode != RateMode::Quality && self.bits(video, count).is_some_and(|bits| (bits as f64) < width as f64 * height as f64 * self.fps_of(video) as f64 * 0.01)
    }

    /// Un réglage tout prêt ; l'encodeur choisi reste celui de l'utilisateur.
    pub fn of(preset: ExportPreset) -> Self {
        let base = Self::default();
        match preset {
            ExportPreset::Light => Self { mode: RateMode::Size, megabytes: 10.0, height: Some(720), fps: Some(30), sound_rate: 96, ..base },
            ExportPreset::Web => Self { quality: 65, height: Some(1080), fps: Some(30), sound_rate: 128, ..base },
            ExportPreset::Archive => Self { quality: 95, ..base },
            ExportPreset::ShortGif => Self { format: VideoFormat::Gif, gif_width: 640, gif_fps: 10, ..base },
        }
    }

    /// Le réglage tout prêt qui donnerait le même fichier.
    pub fn preset(&self) -> Option<ExportPreset> { ExportPreset::ALL.into_iter().find(|p| Self::of(*p).what() == self.what()) }

    /// Seulement ce qui sert à ce format : le reste garde le dernier choix, sans rien changer au fichier.
    fn what(&self) -> Self {
        let base = Self { format: self.format, ..Self::default() };
        match self.format {
            VideoFormat::Gif => Self { gif_width: self.gif_width, gif_fps: self.gif_fps, gif_loop: self.gif_loop, ..base },
            VideoFormat::Sound => Self { sound_rate: self.sound_rate, ..base },
            _ => Self {
                mode: self.mode, height: self.height, width: if self.height.is_none() { self.width } else { None }, fps: self.fps, sound: self.sound,
                sound_rate: if self.sound { self.sound_rate } else { 192 },
                quality: if self.mode == RateMode::Quality { self.quality } else { 75 },
                megabits: if self.mode == RateMode::Bitrate { self.megabits } else { 8.0 },
                megabytes: if self.mode == RateMode::Size { self.megabytes } else { 10.0 },
                ..base
            },
        }
    }
}

#[derive(Clone, Debug, PartialEq)]
pub struct VideoInfo {
    pub path: PathBuf,
    pub width: i32,
    pub height: i32,
    pub fps: i32,
    /// À cadence constante ; une image perdue à l'enregistrement compte, la précédente étant prolongée.
    pub frames: i32,
    pub has_sound: bool,
}

impl VideoInfo {
    pub fn time_of(&self, frame: i32) -> i64 { frame as i64 * TICKS_PER_SECOND / self.fps as i64 }
    pub fn seconds_of(&self, count: i32) -> f64 { self.time_of(count) as f64 / TICKS_PER_SECOND as f64 }
}

impl WebcamLook {
    /// Largeur pour une hauteur de 1.
    pub fn aspect(&self) -> f64 { if self.round { 1.0 } else { 16.0 / 9.0 } }
    /// Arrondi des coins, pour une hauteur de 1.
    pub fn radius(&self) -> f64 { if self.round { 0.5 } else { 0.08 } }

    /// Place dans ce qui est filmé, aux mêmes coordonnées.
    pub fn place_in(&self, content: PixelRect) -> PixelRect {
        let side = content.width.min(content.height) as f64;
        let height = side * match self.size { WebcamSize::Small => 0.2, WebcamSize::Medium => 0.28, WebcamSize::Large => 0.4 };
        let height = height.min(content.width as f64 * 0.45 / self.aspect());
        let (w, h, margin) = (round(height * self.aspect()) as i32, round(height) as i32, round(side * 0.03) as i32);
        let left = matches!(self.corner, WebcamCorner::BottomLeft | WebcamCorner::TopLeft);
        let top = matches!(self.corner, WebcamCorner::TopLeft | WebcamCorner::TopRight);
        PixelRect::new(if left { content.x + margin } else { content.right() - margin - w }, if top { content.y + margin } else { content.bottom() - margin - h }, w, h)
    }

    /// Part de l'image de la webcam gardée en largeur et en hauteur : elle remplit la forme, sans être déformée.
    pub fn kept(&self, width: i32, height: i32) -> (f64, f64) {
        let aspect = width as f64 / height as f64;
        if aspect > self.aspect() { (self.aspect() / aspect, 1.0) } else { (1.0, aspect / self.aspect()) }
    }
}
