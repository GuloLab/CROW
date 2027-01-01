//! Filmer l'écran (REC-01 à REC-13) : la vidéo en cours, sa barre, l'aperçu de la webcam, et ce que CROW en dit.
use crate::{app::app, names::TEST, overlay::{bars::{Live, display_of}, frame::Frame, paint, selector::RecordTarget}, settings::label, ui::{self, Pane, PaneStyle}, windows::{film as desk, is_wayland, snapshot, surface::{self, Dib}}};
use crow_core::{Moment, PixelRect, Rect, export, hotkey::{Hotkey, HotkeyAction, Key, Modifiers}, log, selection::{INK, PLUME, RED}, settings::WebcamLook, strings};
use crow_media::{TICKS_PER_SECOND, lost::{self, Outcome, Recovery, VideoFiles}, marks::{InputMarks, Shortcut}, recording::{Recorder, Recording, RecordingEnd, SoundInput}, system::{self, file::Files, film::Request}, webcam::Webcam};
use skia_safe::{AlphaType, ColorType, Data, FilterMode, Image, ImageInfo, MipmapMode, Paint, PaintStyle, RRect, SamplingOptions, canvas::SrcRectConstraint, images};
use std::{cell::RefCell, path::{Path, PathBuf}, rc::Rc, sync::{Arc, Condvar, Mutex, PoisonError}, time::Duration};

const PAUSE: &str = "M4 1.3H6.7V14.7H4ZM9.3 1.3H12V14.7H9.3Z";
const PLAY: &str = "M4 1.3L14.7 8L4 14.7Z";
const STOP: &str = "M0 0H16V16H0Z";
/// À la fermeture de CROW : la copie finale d'une longue vidéo peut prendre du temps, et le fichier est lisible même sans elle.
const LAST_WAIT: Duration = Duration::from_secs(20);

/// La vidéo en cours.
struct Filming { recorder: Arc<Recorder>, camera: Option<Arc<Webcam>>, frame: Option<Rc<Frame>>, bar: Rc<Live>, button: RefCell<String>, over: Arc<Over> }
#[derive(Default)]
struct Over(Mutex<bool>, Condvar);
thread_local!(static NOW: RefCell<Option<Rc<Filming>>> = const { RefCell::new(None) });
fn current() -> Option<Rc<Filming>> { NOW.with_borrow(|n| n.clone()) }

pub fn is_filming() -> bool { current().is_some() }
pub fn is_paused() -> bool { current().is_some_and(|f| f.recorder.is_paused()) }
pub fn pause(on: bool) {
    let Some(f) = current().filter(|f| !f.recorder.is_stopping()) else { return };
    if on { f.recorder.pause(); } else { f.recorder.resume(); }
    f.refresh(); // sans attendre le prochain relevé
    app().follow_film();
}
pub fn stop() { if let Some(f) = current() { f.recorder.stop(); f.refresh(); } }

/// À la fermeture de CROW : la vidéo en cours est finalisée, puis gardée.
pub fn finish() {
    let Some(f) = current() else { return };
    f.recorder.stop();
    drop(f.over.1.wait_timeout_while(f.over.0.lock().unwrap_or_else(PoisonError::into_inner), LAST_WAIT, |over| !*over));
}

pub fn has_microphone() -> bool { TEST.is_some() || system::sound::has_microphone() }
/// À demander hors du fil d'interface.
pub fn has_webcam() -> bool { TEST.is_some() || !system::webcam::all().is_empty() }

/// Filme jusqu'à l'arrêt ; rend la vidéo, ou rien si elle n'a pas pu être faite.
pub async fn run(target: RecordTarget, frame: Option<Rc<Frame>>, camera: Option<Camera>) -> Option<PathBuf> {
    let app = app();
    let s = app.settings.borrow().clone();
    let path = app.paths.videos.join(export::file_name(Moment::now()) + ".mp4");
    let recorder = Recorder::new(path, s.video_fps, system::now, camera.as_ref().map(|c| c.webcam.clone()));
    let own = s.hotkey_of(HotkeyAction::Pause).map(|h| Shortcut { modifiers: h.modifiers.bits(), key: h.key.code().into() });
    let request = Request {
        open: desk::scene(target, s.show_pointer || s.show_clicks), quality: s.video_quality, hardware: true,
        marks: (s.show_clicks || s.show_keys).then(|| InputMarks::new(s.show_clicks, s.show_keys, desk::swapped(), own)), name: |k| Key::from_code(k.key as u8).map(|key| label(Hotkey { modifiers: Modifiers::from_bits(k.modifiers), key })).unwrap_or_default(),
        camera: camera.as_ref().map(|c| (c.webcam.clone(), s.webcam)),
        sounds: [(s.record_sound, false), (s.record_microphone, true)].into_iter().filter(|w| w.0).map(|(_, microphone)| SoundInput { microphone, device: None }).collect(),
        test: TEST.is_some(),
    };
    let filming = Rc::new(Filming {
        recorder: recorder.clone(), camera: camera.as_ref().map(|c| c.webcam.clone()), frame, over: Arc::default(), button: RefCell::default(),
        bar: Live::new(strings::RECORDING_TITLE, |i| if i == 0 { pause(!is_paused()); } else { stop(); }),
    });
    NOW.set(Some(filming.clone()));
    app.follow_film();
    filming.refresh();
    if let Some(d) = display_of(target.zone) { filming.bar.show(d, target.zone); }
    let timer = slint::Timer::default();
    let f = filming.clone();
    timer.start(slint::TimerMode::Repeated, Duration::from_millis(200), move || f.refresh());

    let over = filming.over.clone();
    let done = ui::job(move || {
        struct Said(Arc<Over>);
        impl Drop for Said { fn drop(&mut self) { *self.0.0.lock().unwrap_or_else(PoisonError::into_inner) = true; self.0.1.notify_all(); } }
        let _said = Said(over); // même si ce fil plante
        recorder.run(&Files, |_, part| system::film::film(&recorder, part, request))
    }).await;
    drop(timer);
    filming.bar.hide();
    if let Some(frame) = &filming.frame { frame.hide(); }
    NOW.set(None);
    match done {
        Ok(video) => {
            log::info_numbers(if video.hardware { "Vidéo par la carte graphique : millisecondes, images, perdues" } else { "Vidéo par le processeur : millisecondes, images, perdues" }, &[video.length / 10_000, video.frames as i64, video.dropped as i64]);
            if let Some(why) = video.copy_error { log::error("Copie finale de la vidéo", &std::io::Error::from(why)); }
            let usable = !lost::is_work(&video.path);
            if !usable || video.end != RecordingEnd::Normal || video.sound_lost || lost_share(&video) > 1.0 { app.tell_about(strings::VIDEO_SAVED_TITLE, &about(&video), &video.path); }
            usable.then_some(video.path)
        }
        Err(e) => {
            log::error("Vidéo", &e);
            if lost::is_full(&e) { app.tell(strings::VIDEO_FULL_TITLE, strings::VIDEO_FULL_TEXT); } else { app.tell(strings::VIDEO_FAILED_TITLE, strings::VIDEO_FAILED_TEXT); }
            None
        }
    }
}

impl Filming {
    fn refresh(&self) {
        let (r, b) = (&self.recorder, &self.bar.bar.ui);
        let (still, elapsed) = (r.is_paused(), r.elapsed());
        b.set_light(true);
        b.set_icon_ink(ui::slint_color(if still { ui::palette().mark() } else { RED }));
        b.set_warning(self.problems().into());
        if r.is_stopping() {
            b.set_text("…".into());
            b.set_said(strings::RECORDING_SAVING.into());
            self.bar.set_buttons(&[]);
            if let Some(f) = &self.frame { f.hide(); }
            return;
        }
        b.set_text(clock(elapsed).into());
        if let Some(f) = &self.frame { f.paint(!still && elapsed > 0); }
        let does = if still { strings::RECORDING_RESUME } else { strings::RECORDING_PAUSE };
        let hold = match app().hotkeys().of(HotkeyAction::Pause) { Some(h) => format!("{does} ({})", label(h)), None => does.into() };
        if *self.button.borrow() == hold { return; } // refaits à chaque relevé, les boutons perdraient leur infobulle
        self.bar.set_buttons(&[(if still { PLAY } else { PAUSE }, hold.clone(), 0), (STOP, strings::RECORDING_STOP.into(), 2)]);
        self.button.replace(hold);
    }

    /// Ce qui manque à la vidéo en cours, une ligne par défaut ; vide si tout va bien.
    fn problems(&self) -> String {
        let r = &self.recorder;
        let (lost, mute, webcam) = if cfg!(windows) { (strings::RECORDING_MICROPHONE_TIP, strings::RECORDING_MUTE_TIP, strings::RECORDING_WEBCAM_TIP) } else { (strings::DESK_MICROPHONE_TIP, strings::DESK_MUTE_TIP, strings::DESK_WEBCAM_TIP) };
        let microphone = if r.is_missing(true) { Some(lost) } else if r.is_microphone_mute() { Some(mute) } else { None };
        [microphone, r.is_missing(false).then_some(strings::RECORDING_SOUND_TIP), self.camera.as_ref().is_some_and(|c| c.missing()).then_some(webcam), (r.hardware() == Some(false)).then_some(strings::RECORDING_SOFTWARE_TIP)]
            .into_iter().flatten().collect::<Vec<_>>().join("\n")
    }
}

// --- Webcam ---

/// La webcam, allumée dès le compte à rebours, et son aperçu là où elle sera dans la vidéo. S'éteint avec cet objet.
pub struct Camera { webcam: Arc<Webcam>, _preview: Rc<slint::Timer> }
impl Drop for Camera { fn drop(&mut self) { self.webcam.close(); } }

impl Camera {
    pub fn open(target: RecordTarget) -> Option<Camera> {
        // Le premier encodeur d'un programme met près d'une demi-seconde à venir : le compte à rebours la prend.
        std::thread::spawn(move || system::file::warm_up(target.zone.width, target.zone.height));
        let (id, look) = { let app = app(); let s = app.settings.borrow(); if !s.show_webcam { return None; } (s.webcam_id.clone(), s.webcam) };
        let webcam = system::webcam::open(id, TEST.is_some());
        let timer = Rc::new(slint::Timer::default());
        let (camera, preview) = (webcam.clone(), Rc::downgrade(&timer));
        ui::spawn(async move {
            if is_wayland() { return; } // une fenêtre n'y choisit pas sa place
            // Elle-même n'est pas filmée, et les clics la traversent.
            let Some(pane) = Pane::new(PaneStyle { title: strings::WEBCAM, layered: true, hidden_from_captures: true, ..Default::default() }, |_| {}).await else { return };
            let Some(timer) = preview.upgrade() else { return };
            if !surface::is_excluded(pane.handle) { log::info("Aperçu de la webcam refusé : il serait filmé"); return; }
            let (mut place, mut seen, mut image) = (PixelRect::default(), 0, None);
            timer.start(slint::TimerMode::Repeated, Duration::from_millis(33), move || {
                if camera.is_closed() || surface::is_filmed(place) { surface::hide(pane.handle); return; } // vidéo finie ; ou, sous Linux, commencée : la webcam y serait deux fois
                let content = if target.window == 0 { target.zone } else { snapshot::bounds(target.window).unwrap_or_default() };
                let now = if content.is_empty() { place } else { look.place_in(content) };
                let changed = camera.read(&mut seen, |pixels, w, h| image = images::raster_from_data(&ImageInfo::new((w, h), ColorType::BGRA8888, AlphaType::Opaque, None), Data::new_copy(pixels), w as usize * 4));
                if !changed && now == place || now.is_empty() { return; }
                let first = place.is_empty();
                place = now;
                let Some(mut dib) = Dib::new(now.width, now.height) else { return };
                draw(&mut dib, image.as_ref(), look, pane.scale());
                dib.show_layered(pane.handle, (now.x, now.y), 255);
                if first { surface::place(pane.handle, now, true); surface::pass(pane.handle, true); }
            });
        });
        Some(Camera { webcam, _preview: timer })
    }
}

/// Comme dans un miroir ; la vidéo, elle, est à l'endroit.
fn draw(dib: &mut Dib, image: Option<&Image>, look: WebcamLook, scale: f64) {
    let (w, h) = (dib.width as f64, dib.height as f64);
    paint::on(dib, false, |c| {
        let radius = (h * look.radius()) as f32;
        let shape = RRect::new_rect_xy(paint::sk(Rect::new(0.0, 0.0, w, h)), radius, radius);
        c.draw_rrect(shape, &paint::smooth(INK));
        if let Some(image) = image {
            let (iw, ih) = (image.width() as f64, image.height() as f64);
            let (kw, kh) = look.kept(image.width(), image.height());
            let part = paint::sk(Rect::new(iw * (1.0 - kw) / 2.0, ih * (1.0 - kh) / 2.0, iw * kw, ih * kh));
            c.save();
            c.clip_rrect(shape, None, true);
            c.translate((w as f32, 0.0));
            c.scale((-1.0, 1.0));
            c.draw_image_rect_with_sampling_options(image, Some((&part, SrcRectConstraint::Strict)), paint::sk(Rect::new(0.0, 0.0, w, h)), SamplingOptions::new(FilterMode::Linear, MipmapMode::None), &Paint::default());
            c.restore();
        }
        let thick = (2.0 * scale) as f32;
        let mut edge = paint::smooth(PLUME);
        edge.set_style(PaintStyle::Stroke).set_stroke_width(thick);
        c.draw_rrect(shape.with_inset((thick / 2.0, thick / 2.0)), &edge);
    });
}

// --- Vidéos interrompues, et ce que CROW dit des vidéos ---

/// Remet en état, sans rien demander, les vidéos qu'un arrêt brutal a coupées (REC-06).
pub fn recover() {
    let folder = app().paths.videos.clone();
    ui::spawn(async move {
        let all = ui::job(move || recovered(&Files, &folder)).await;
        let Some((title, text, path)) = about_all(&all) else { return };
        for v in &all { log::info_numbers(match v.outcome { Outcome::Recovered => "Vidéo reprise, octets coupés", Outcome::Damaged => "Vidéo abîmée, octets coupés", _ => "Vidéo à reprendre plus tard, octets coupés" }, &[v.trimmed as i64]); }
        app().tell_about(title, &text, &path);
    });
}

/// Celles qui n'avaient encore aucune image sont effacées sans rien en dire.
fn recovered(files: &impl VideoFiles, folder: &Path) -> Vec<Recovery> {
    let parts = lost::find(folder).unwrap_or_else(|e| { log::error("Recherche des vidéos interrompues", &e); vec![] });
    parts.iter().map(|p| lost::recover(files, p)).filter(|v| v.outcome != Outcome::Empty).collect()
}

/// 1:05, ou 1:02:05 au-delà d'une heure.
pub fn clock(time: i64) -> String {
    let s = time / TICKS_PER_SECOND;
    if s >= 3600 { format!("{}:{:02}:{:02}", s / 3600, s / 60 % 60, s % 60) } else { format!("{}:{:02}", s / 60, s % 60) }
}

fn name(path: &Path) -> String { path.file_name().unwrap_or_default().to_string_lossy().into_owned() }

/// Images perdues, en pour cent.
fn lost_share(video: &Recording) -> f64 { 100.0 * video.dropped as f64 / (video.frames + video.dropped).max(1) as f64 }

/// Message de fin, le plus important d'abord : Windows n'en montre que 255 caractères.
fn about(video: &Recording) -> String {
    let mut text = strings::format(strings::VIDEO_SAVED_TEXT, &[&name(&video.path), &clock(video.length)]);
    match video.end {
        RecordingEnd::Normal => {}
        RecordingEnd::DiskFull => text = format!("{} {text}", strings::VIDEO_FULL_STOP_TEXT),
        RecordingEnd::Failed => text = format!("{} {text}", strings::VIDEO_CUT_TEXT),
    }
    let mut add = |more: &str| { text.push(' '); text.push_str(more); };
    if lost::is_work(&video.path) { add(strings::VIDEO_UNSETTLED_TEXT); }
    if lost_share(video) > 1.0 { add(&strings::format(strings::VIDEO_LOST_TEXT, &[&lost_share(video).ceil()])); }
    if video.sound_lost { add(strings::VIDEO_SOUND_LOST_TEXT); }
    text
}

/// Titre, texte, et fichier à montrer ; `None` s'il n'y a rien à dire.
fn about_all(all: &[Recovery]) -> Option<(&'static str, String, PathBuf)> {
    let saved: Vec<_> = all.iter().filter(|v| v.outcome == Outcome::Recovered).collect();
    let shown = saved.last().copied().or(all.last())?.path.clone();
    let mut text = match saved[..] {
        [] => String::new(),
        [one] => strings::format(strings::VIDEO_SAVED_TEXT, &[&name(&one.path), &clock(one.length)]),
        _ => strings::format(strings::VIDEO_RECOVERED_MANY, &[&saved.len()]),
    };
    if let Some(v) = all.iter().find(|v| v.outcome != Outcome::Recovered) {
        if !text.is_empty() { text.push('\n'); }
        text += &strings::format(if v.outcome == Outcome::Damaged { strings::VIDEO_DAMAGED_TEXT } else { strings::VIDEO_WAITING_TEXT }, &[&name(&v.path)]);
    }
    Some((if saved.is_empty() { strings::VIDEO_LOST_TITLE } else { strings::VIDEO_RECOVERED_TITLE }, text, shown))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn messages_say_what_happened_and_what_is_left() {
        let of = |outcome, name: &str| Recovery { outcome, path: Path::new(r"C:\v").join(name), length: 75 * TICKS_PER_SECOND, trimmed: 0, error: None };
        let (good, bad, wait) = (|| of(Outcome::Recovered, "a.mp4"), || of(Outcome::Damaged, "b_abîmée.mp4"), || of(Outcome::Waiting, "c.part.mp4"));
        for (all, shown) in [(vec![good()], "a.mp4"), (vec![good(), good()], "a.mp4"), (vec![good(), bad()], "a.mp4"), (vec![bad()], "b_abîmée.mp4"), (vec![wait()], "c.part.mp4")] {
            let (title, text, path) = about_all(&all).unwrap();
            println!("{title} | {text}");
            assert_eq!(shown, name(&path));
            assert!((20..=255).contains(&text.chars().count()));
        }
        assert!(about_all(&[]).is_none());
        for end in [RecordingEnd::Normal, RecordingEnd::DiskFull, RecordingEnd::Failed] {
            for file in ["CROW_2026-12-20_101500.mp4", "CROW_2026-12-20_101500.part.mp4"] {
                let text = about(&Recording { path: Path::new(r"C:\v").join(file), length: 75 * TICKS_PER_SECOND, frames: 4500, dropped: 0, hardware: true, ordinary: true, sound_lost: false, end, copy_error: None });
                println!("{text}");
                assert!(text.contains(file) && text.contains("1:15") && (20..=255).contains(&text.chars().count()));
            }
        }
        assert_eq!(("0:05", "1:02:05"), (&*clock(5 * TICKS_PER_SECOND), &*clock(3725 * TICKS_PER_SECOND)));
    }
}
