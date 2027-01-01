//! Ce que fait la fenêtre d'export (REC-12), sans ses contrôles : ce qu'elle propose, refuse et annonce.
use crate::{lost, options::*, rules::{ExportError, MOST_SOUND}};
use crow_core::strings;
use std::collections::HashMap;

/// Texte, et ce qui empêche ce choix.
pub type Choice = (String, Option<String>);
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum List { Preset, Format, Size, Fps, Mode, Encoder, SoundRate, GifFps }
/// Les nombres à taper.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Number { Width, Megabits, Megabytes, GifWidth }
impl Number { pub const ALL: [Number; 4] = [Number::Width, Number::Megabits, Number::Megabytes, Number::GifWidth]; }

pub const FILMS: [VideoFormat; 3] = [VideoFormat::H264, VideoFormat::Hevc, VideoFormat::Av1];
const FORMATS: [VideoFormat; 5] = [VideoFormat::H264, VideoFormat::Hevc, VideoFormat::Av1, VideoFormat::Gif, VideoFormat::Sound];
const MODES: [RateMode; 3] = [RateMode::Quality, RateMode::Bitrate, RateMode::Size];
const ENCODERS: [EncoderChoice; 3] = [EncoderChoice::Auto, EncoderChoice::Hardware, EncoderChoice::Software];

pub struct ExportForm {
    video: VideoInfo,
    kept: i32,
    options: VideoExportOptions,
    able: HashMap<(VideoFormat, bool), bool>, // vide tant que l'essai des encodeurs n'est pas fini
    texts: [String; 4],
    refused: bool,
    heavy: bool, // un extrait n'a pas pu être encodé avec ces réglages, ou pas sous la taille voulue
    weight: Option<u64>,
}

impl ExportForm {
    /// `kept` : nombre d'images gardées.
    pub fn new(video: VideoInfo, kept: i32, options: VideoExportOptions) -> ExportForm {
        let mut form = ExportForm { video, kept, options, able: HashMap::new(), texts: Default::default(), refused: false, heavy: false, weight: None };
        form.refresh(None);
        form
    }
    pub fn options(&self) -> VideoExportOptions { self.options }
    pub fn video(&self) -> &VideoInfo { &self.video }

    /// Vrai tant que l'essai n'est pas fini : un choix n'est grisé qu'en connaissance de cause.
    fn can(&self, format: VideoFormat, hardware: bool) -> bool { self.able.get(&(format, hardware)).is_none_or(|yes| *yes) }
    fn heights(&self) -> Vec<i32> { HEIGHTS.into_iter().filter(|h| *h < self.video.height).collect() }
    fn rates(&self) -> Vec<i32> { RATES.into_iter().filter(|r| *r < self.video.fps).collect() }
    fn gif_rates(&self) -> Vec<i32> { GIF_RATES.into_iter().filter(|r| *r <= self.video.fps || *r == 5).collect() }

    /// Ce que propose une liste, et le rang du choix fait.
    pub fn choices(&self, list: List) -> (Vec<Choice>, usize) {
        let o = &self.options;
        let free = |texts: &[&str]| texts.iter().map(|t| (t.to_string(), None)).collect::<Vec<Choice>>();
        let place = |of: &[i32], v: i32| of.iter().position(|x| *x == v);
        let of = |e: Option<&str>| e.map(str::to_owned);
        match list {
            List::Preset => (free(&[strings::EXPORT_CUSTOM, strings::EXPORT_LIGHT, strings::EXPORT_WEB, strings::EXPORT_ARCHIVE, strings::EXPORT_SHORT_GIF]), o.preset().and_then(|p| ExportPreset::ALL.iter().position(|x| *x == p)).map_or(0, |i| i + 1)),
            List::Format => (FORMATS.map(|f| (name_of(f).to_owned(), of(match f {
                VideoFormat::Sound if !self.video.has_sound => Some(strings::EXPORT_NO_SOUND),
                f if FILMS.contains(&f) && !self.can(f, true) && !self.can(f, false) => Some(strings::EXPORT_NO_ENCODER),
                _ => None,
            }))).to_vec(), FORMATS.iter().position(|f| *f == o.format).unwrap_or(0)),
            List::Size => {
                let size = |height| VideoExportOptions { height, width: None, format: VideoFormat::H264, ..*o }.size_of(&self.video);
                let ((w, h), heights) = (size(None), self.heights());
                let mut all = vec![(strings::format(strings::EXPORT_WHOLE, &[&w, &h]), None)];
                all.extend(heights.iter().map(|h| (strings::format(strings::EXPORT_HEIGHT, &[h, &size(Some(*h)).0]), None)));
                all.push((strings::EXPORT_FREE.to_owned(), None));
                (all, match (o.height, o.width) { (Some(h), _) => place(&heights, h).map_or(0, |i| i + 1), (None, Some(_)) => heights.len() + 1, _ => 0 })
            }
            List::Fps => {
                let rates = self.rates();
                let mut all = vec![(strings::format(strings::EXPORT_SAME_FPS, &[&self.video.fps]), None)];
                all.extend(rates.iter().map(|r| (strings::format(strings::EXPORT_FPS, &[r]), None)));
                (all, o.fps.and_then(|fps| place(&rates, fps)).map_or(0, |i| i + 1))
            }
            List::Mode => (free(&[strings::EXPORT_BY_QUALITY, strings::EXPORT_BY_RATE, strings::EXPORT_BY_SIZE]), MODES.iter().position(|m| *m == o.mode).unwrap_or(0)),
            List::Encoder => (vec![
                (strings::EXPORT_AUTO.to_owned(), None),
                (strings::EXPORT_HARDWARE.to_owned(), of((!self.can(o.format, true)).then_some(strings::EXPORT_NO_HARDWARE))),
                (strings::EXPORT_SOFTWARE.to_owned(), of((!self.can(o.format, false)).then_some(strings::EXPORT_NO_SOFTWARE))),
            ], ENCODERS.iter().position(|e| *e == o.encoder).unwrap_or(0)),
            List::SoundRate => (SOUND_RATES.iter().map(|r| (strings::format(strings::EXPORT_KILOBITS, &[r]), (*r > MOST_SOUND).then(|| strings::format(strings::EXPORT_SOUND_LIMIT, &[&MOST_SOUND])))).collect(), place(&SOUND_RATES, o.sound_rate).unwrap_or(0)),
            List::GifFps => {
                let rates = self.gif_rates();
                let near = rates.iter().enumerate().min_by_key(|(_, r)| (*r - o.gif_fps).abs()).map_or(0, |(i, _)| i);
                (rates.iter().map(|r| (strings::format(strings::EXPORT_FPS, &[r]), None)).collect(), near)
            }
        }
    }

    /// Un choix grisé ne change rien. Comme `set`, vrai si la taille est à prévoir de nouveau.
    pub fn pick(&mut self, list: List, i: usize) -> bool {
        if self.choices(list).0.get(i).is_none_or(|c| c.1.is_some()) { return false; }
        let (o, heights) = (self.options, self.heights());
        self.set(match list {
            List::Preset => match i.checked_sub(1) { Some(i) => VideoExportOptions { encoder: o.encoder, ..VideoExportOptions::of(ExportPreset::ALL[i]) }, None => return false },
            List::Format => VideoExportOptions { format: FORMATS[i], ..o },
            List::Size if i == 0 => VideoExportOptions { height: None, width: None, ..o },
            List::Size if i <= heights.len() => VideoExportOptions { height: Some(heights[i - 1]), width: None, ..o },
            List::Size => VideoExportOptions { height: None, width: Some(o.size_of(&self.video).0), ..o },
            List::Fps => VideoExportOptions { fps: i.checked_sub(1).map(|i| self.rates()[i]), ..o },
            List::Mode => VideoExportOptions { mode: MODES[i], ..o },
            List::Encoder => VideoExportOptions { encoder: ENCODERS[i], ..o },
            List::SoundRate => VideoExportOptions { sound_rate: SOUND_RATES[i], ..o },
            List::GifFps => VideoExportOptions { gif_fps: self.gif_rates()[i], ..o },
        })
    }
    pub fn set(&mut self, wanted: VideoExportOptions) -> bool { self.change(wanted, None) }

    fn change(&mut self, wanted: VideoExportOptions, typing: Option<Number>) -> bool {
        if wanted == self.options { return false; }
        self.options = wanted;
        (self.refused, self.heavy) = (false, false);
        self.refresh(typing);
        true
    }

    /// Si la case sert, sa valeur, et ses limites.
    fn number(&self, n: Number) -> (bool, f64, f64, f64) {
        let (o, wide) = (&self.options, self.video.width);
        let widest = wide.max(LEAST_WIDTH) as f64;
        match n {
            Number::Width => (o.is_film() && o.height.is_none() && o.width.is_some(), o.width.unwrap_or(wide).min(wide) as f64, LEAST_WIDTH as f64, widest),
            Number::Megabits => (o.is_film() && o.mode == RateMode::Bitrate, o.megabits, 0.1, 500.0),
            Number::Megabytes => (o.has_limit(), o.megabytes, 0.1, 100_000.0),
            Number::GifWidth => (o.format == VideoFormat::Gif, o.gif_width.min(wide) as f64, LEAST_WIDTH as f64, widest),
        }
    }
    pub fn is_used(&self, n: Number) -> bool { self.number(n).0 }
    pub fn text(&self, n: Number) -> &str { &self.texts[n as usize] }

    /// La case où l'on écrit garde son texte, même faux. Comme `set`, vrai si la taille est à prévoir de nouveau.
    pub fn typed(&mut self, n: Number, text: &str) -> bool {
        text.clone_into(&mut self.texts[n as usize]);
        let (_, now, least, most) = self.number(n);
        match read(text).filter(|v| *v >= least && *v <= most && Some(*v) != read(&write(now))) {
            Some(v) => self.change(match n {
                Number::Width => VideoExportOptions { width: Some(v as i32), ..self.options },
                Number::Megabits => VideoExportOptions { megabits: v, ..self.options },
                Number::Megabytes => VideoExportOptions { megabytes: v, ..self.options },
                Number::GifWidth => VideoExportOptions { gif_width: v as i32, ..self.options },
            }, Some(n)),
            None => false, // illisible : `problem` le dit, sans que rien ne change
        }
    }

    /// Les encodeurs ont été essayés.
    pub fn tested(&mut self, able: HashMap<(VideoFormat, bool), bool>) -> bool {
        self.able = able;
        let before = self.options;
        self.options = self.possible(before); // sans toucher aux nombres : on y tape peut-être déjà
        if self.options == before { return false; }
        (self.refused, self.heavy) = (false, false);
        true
    }

    /// Ce que cette vidéo et cet ordinateur permettent.
    fn possible(&self, mut o: VideoExportOptions) -> VideoExportOptions {
        if o.format == VideoFormat::Sound && !self.video.has_sound || o.is_film() && !self.can(o.format, true) && !self.can(o.format, false) { o.format = VideoFormat::H264; }
        if o.is_film() && o.encoder != EncoderChoice::Auto && !self.can(o.format, o.encoder == EncoderChoice::Hardware) { o.encoder = EncoderChoice::Auto; }
        o.sound_rate = o.sound_rate.min(MOST_SOUND);
        o
    }

    fn refresh(&mut self, typing: Option<Number>) {
        self.options = self.possible(self.options);
        for n in Number::ALL.into_iter().filter(|n| Some(*n) != typing) {
            let now = write(self.number(n).1);
            if read(self.text(n)) != read(&now) { self.texts[n as usize] = now; }
        }
    }

    /// Ce qui empêche d'exporter.
    pub fn problem(&self) -> Option<String> {
        for n in Number::ALL {
            let (used, _, least, most) = self.number(n);
            if used && !read(self.text(n)).is_some_and(|v| v >= least && v <= most) { return Some(strings::format(strings::EXPORT_NUMBER, &[&write(least), &write(most)])); }
        }
        let why = if self.options.is_film() && self.options.bits(&self.video, self.kept).is_none() { strings::EXPORT_TOO_SMALL }
            else if self.refused { strings::EXPORT_REFUSED } else if self.heavy { strings::EXPORT_HEAVY } else { return None };
        Some(why.to_owned())
    }

    /// Le problème, ou ce que sera le fichier.
    pub fn about(&self) -> String {
        self.problem().unwrap_or_else(|| {
            let weight = self.weight.map_or_else(|| strings::EXPORT_WEIGHING.to_owned(), |b| strings::format(strings::EXPORT_WEIGHT, &[&size(b)]));
            let result = strings::format(strings::EXPORT_RESULT, &[&describe(&self.options, &self.video), &clock(self.video.time_of(self.kept))]);
            format!("{weight}\n{result}{}", if self.options.is_poor(&self.video, self.kept) { format!("\n{}", strings::EXPORT_POOR) } else { String::new() })
        })
    }

    /// La taille est à prévoir ; faux si ces réglages sont déjà refusés.
    pub fn weigh(&mut self) -> bool { self.weight = None; self.problem().is_none() }
    /// `found` : taille prévue pour les réglages affichés. Le dossier provisoire plein n'est pas forcément celui des vidéos.
    pub fn weighed(&mut self, found: Result<u64, ExportError>) {
        let (limit, most) = (self.options.has_limit(), self.options.megabytes * 1e6);
        match found {
            Ok(bytes) => {
                self.heavy = limit && bytes as f64 > most * 1.15; // moins, c'est peut-être l'erreur de la prévision
                self.weight = Some(if limit { bytes.min(most as u64) } else { bytes });
            }
            Err(ExportError::Failed(e)) if lost::is_full(&e) => {}
            Err(_) => self.refused = true,
        }
    }
}

fn name_of(format: VideoFormat) -> &'static str {
    match format { VideoFormat::H264 => strings::EXPORT_H264, VideoFormat::Hevc => strings::EXPORT_HEVC, VideoFormat::Av1 => strings::EXPORT_AV1, VideoFormat::Gif => strings::EXPORT_GIF, VideoFormat::Sound => strings::EXPORT_SOUND }
}

/// « 1280 × 720, 30 images/s » : ce que contiendra le fichier.
pub fn describe(o: &VideoExportOptions, video: &VideoInfo) -> String {
    let (w, h) = o.size_of(video);
    if o.format == VideoFormat::Sound { name_of(o.format).to_owned() } else { strings::format(strings::EXPORT_ABOUT, &[&name_of(o.format), &w, &h, &o.fps_of(video)]) }
}

pub fn size(bytes: u64) -> String {
    if bytes < 1_000_000 { strings::format(strings::KILOBYTES, &[&(bytes / 1000).max(1)]) } else { strings::format(strings::MEGABYTES, &[&format!("{:.1}", bytes as f64 / 1e6).replace('.', ",")]) }
}

/// Durée au centième de seconde. `time` : en unités de 100 ns.
pub fn clock(time: i64) -> String {
    let (hundredths, seconds) = (time / (TICKS_PER_SECOND / 100) % 100, time / TICKS_PER_SECOND);
    let (h, m, s) = (seconds / 3600, seconds / 60 % 60, seconds % 60);
    if h > 0 { format!("{h}:{m:02}:{s:02},{hundredths:02}") } else { format!("{m}:{s:02},{hundredths:02}") }
}

/// La virgule et le point conviennent tous les deux.
fn read(text: &str) -> Option<f64> {
    let text = text.trim();
    if !text.chars().all(|c| c.is_ascii_digit() || c == ',' || c == '.') { return None; } // ni signe, ni exposant
    text.replace(',', ".").parse().ok()
}
fn write(number: f64) -> String { ((number * 100.0).round() / 100.0).to_string().replace('.', ",") }

#[cfg(test)]
mod tests {
    use super::*;

    fn film() -> VideoInfo { VideoInfo { path: "absente.mp4".into(), width: 1280, height: 720, fps: 60, frames: 600, has_sound: true } }
    fn form(options: VideoExportOptions) -> ExportForm { ExportForm::new(film(), 600, options) }
    fn texts(f: &ExportForm, list: List) -> Vec<String> { f.choices(list).0.into_iter().map(|c| c.0).collect() }

    #[test]
    fn each_format_shows_only_its_own_choices() {
        let mut f = form(VideoExportOptions::default());
        assert_eq!(texts(&f, List::Size), ["D'origine : 1280 × 720", "480p : 854 × 480", strings::EXPORT_FREE]); // rien de plus grand que l'original
        assert_eq!(texts(&f, List::Fps).len(), 4); // 60, puis 30, 24 et 15
        assert!(Number::ALL.iter().all(|n| !f.is_used(*n)));
        assert!(f.pick(List::Mode, 2));
        assert!(f.is_used(Number::Megabytes));
        assert!(f.pick(List::Size, 2));
        assert!(f.is_used(Number::Width));
        assert!(f.typed(Number::Width, "801"));
        assert_eq!((f.options().width, f.options().height, f.options().size_of(&film())), (Some(801), None, (800, 450)));
        assert!(f.pick(List::Format, 3));
        assert!(f.is_used(Number::GifWidth) && !f.is_used(Number::Megabytes) && !f.is_used(Number::Width));
        assert!(f.pick(List::Format, 4));
        assert!(Number::ALL.iter().all(|n| !f.is_used(*n)));
    }

    #[test]
    fn presets_fill_everything_and_a_change_makes_them_custom() {
        let mut f = form(VideoExportOptions { encoder: EncoderChoice::Software, ..Default::default() });
        assert!(f.pick(List::Preset, 1));
        assert_eq!(f.options(), VideoExportOptions { encoder: EncoderChoice::Software, ..VideoExportOptions::of(ExportPreset::Light) });
        assert_eq!((f.choices(List::Mode).1, f.text(Number::Megabytes)), (2, "10"));
        assert!(f.typed(Number::Megabytes, "12,5"));
        assert_eq!((f.options().megabytes, f.choices(List::Preset).1), (12.5, 0));
        assert!(f.typed(Number::Megabytes, "12."));
        assert_eq!((f.options().megabytes, f.text(Number::Megabytes)), (12.0, "12.")); // on tape encore
        assert!(f.pick(List::Preset, 4));
        assert_eq!((f.options().format, f.text(Number::GifWidth)), (VideoFormat::Gif, "640"));
    }

    #[test]
    fn a_number_that_makes_no_sense_blocks_the_export() {
        let mut f = form(VideoExportOptions { mode: RateMode::Bitrate, ..Default::default() });
        assert_eq!(f.problem(), None);
        for wrong in ["", "abc", "0", "-3", "1e9", "501", "1.2,3", "inf"] {
            assert!(!f.typed(Number::Megabits, wrong));
            assert_eq!((f.problem(), f.text(Number::Megabits), f.options().megabits), (Some(strings::format(strings::EXPORT_NUMBER, &[&"0,1", &500])), wrong, 8.0));
            assert!(!f.weigh());
        }
        assert!(f.typed(Number::Megabits, "2,5"));
        assert_eq!(f.problem(), None);
        f.pick(List::Mode, 2);
        f.typed(Number::Megabytes, "0,1"); // dix secondes en 100 Ko : moins que le son seul
        assert_eq!(f.about(), strings::EXPORT_TOO_SMALL);
    }

    #[test]
    fn what_cannot_be_encoded_is_disabled_and_says_why() {
        let mut f = ExportForm::new(VideoInfo { has_sound: false, ..film() }, 600, VideoExportOptions { format: VideoFormat::Sound, sound_rate: 256, ..Default::default() });
        assert_eq!((f.options().format, f.options().sound_rate), (VideoFormat::H264, MOST_SOUND)); // ce que cette vidéo et ce système permettent
        let why = |f: &ExportForm, list, i: usize| f.choices(list).0[i].1.clone();
        assert_eq!(why(&f, List::Format, 4).as_deref(), Some(strings::EXPORT_NO_SOUND));
        assert!(!f.pick(List::Format, 4));
        if cfg!(windows) {
            assert_eq!(why(&f, List::SoundRate, 3), Some(strings::format(strings::EXPORT_SOUND_LIMIT, &[&192])));
            assert!(!f.pick(List::SoundRate, 3));
        }
        f.pick(List::Format, 2);
        f.pick(List::Encoder, 1);
        let able = |av1: bool| FILMS.iter().flat_map(|f| [(*f, true), (*f, false)]).map(|k| (k, k.0 != VideoFormat::Av1 || av1 && !k.1)).collect();
        assert!(f.tested(able(true))); // seulement par le processeur : le choix fait redevient automatique
        assert_eq!((f.options().encoder, why(&f, List::Encoder, 1).as_deref()), (EncoderChoice::Auto, Some(strings::EXPORT_NO_HARDWARE)));
        assert!(f.tested(able(false)));
        assert_eq!((f.options().format, why(&f, List::Format, 2).as_deref()), (VideoFormat::H264, Some(strings::EXPORT_NO_ENCODER)));
    }

    #[test]
    fn the_expected_size_is_told_or_refused() {
        let mut f = form(VideoExportOptions { mode: RateMode::Size, megabytes: 10.0, ..Default::default() });
        assert!(f.weigh() && f.about().starts_with(strings::EXPORT_WEIGHING));
        f.weighed(Ok(11_000_000)); // l'erreur de la prévision : le fichier tiendra
        assert!(f.about().starts_with("Environ 10,0 Mo\n") && f.about().ends_with("durée 0:10,00"), "{}", f.about());
        f.weighed(Ok(12_000_000));
        assert_eq!(f.about(), strings::EXPORT_HEAVY);
        assert!(f.pick(List::Mode, 0));
        f.weighed(Err(ExportError::Failed(std::io::Error::from_raw_os_error(0x8007_0070_u32 as i32)))); // disque provisoire plein
        assert_eq!(f.problem(), None);
        f.weighed(Err(ExportError::TooLow));
        assert_eq!(f.about(), strings::EXPORT_REFUSED);
        assert_eq!([size(1), size(999_999), size(1_500_000)], ["1 Ko", "999 Ko", "1,5 Mo"]);
        assert_eq!([clock(125_000_000), clock(36_610_000_000)], ["0:12,50", "1:01:01,00"]);
    }
}
