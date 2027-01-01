//! Revoir une vidéo, en retirer des passages et l'enregistrer en MP4 ou en GIF. L'original n'est jamais modifié.
mod export;
mod timeline;

use crate::{app::{app, name_of}, names, ui::{self, Entry, VideoWindow}, windows::{screens, shell, surface}};
use crow_core::{log, strings};
use crow_media::{cut::VideoCut, export_form::{clock, describe, size}, lost, options::{RateMode, VideoExportOptions, VideoFormat}, player::Player, recording::bitrate, rules::{ExportError, GifSize, VideoInfo}, session::VideoSession, system};
use slint::{CloseRequestResponse, ComponentHandle, platform::Key};
use std::{cell::{Cell, RefCell}, path::{Path, PathBuf}, rc::Rc, sync::{Arc, Condvar, Mutex, PoisonError, atomic::{AtomicBool, Ordering::Relaxed}}, time::Duration};
use timeline::Timeline;

const LONG_GIF: f64 = 30.0; // secondes
const DRAG: f64 = 4.0; // le seuil de Windows, en dessous duquel un clic reste un clic

struct Viewer {
    path: PathBuf,
    ui: VideoWindow,
    /// Une fois la vidéo lue.
    open: RefCell<Option<(VideoInfo, VideoSession)>>,
    player: RefCell<Option<Player>>,
    playing: Cell<bool>,
    gesture: Cell<Option<Gesture>>,
    /// Arrête l'export en cours.
    export: RefCell<Option<Arc<AtomicBool>>>,
    saved: RefCell<Option<PathBuf>>, // dernier fichier écrit
    closed: Cell<bool>,
}
/// `trim` : poignée tenue, celle du début ou non. `from` : où le bouton a été enfoncé.
#[derive(Clone, Copy)]
struct Gesture { trim: Option<bool>, from: f64, dragged: bool }

thread_local!(static VIEWERS: RefCell<Vec<Rc<Viewer>>> = const { RefCell::new(vec![]) }); // fermée, une fenêtre y reste tant que son export dure
fn same(a: &Path, b: &Path) -> bool { a.to_string_lossy().to_lowercase() == b.to_string_lossy().to_lowercase() }
fn of(path: &Path) -> Vec<Rc<Viewer>> { VIEWERS.with_borrow(|v| v.iter().filter(|v| same(&v.path, path)).cloned().collect()) }

/// Exports en cours, sur leurs fils.
static WRITING: (Mutex<usize>, Condvar) = (Mutex::new(0), Condvar::new());
struct Writing;
impl Writing { fn new() -> Writing { *WRITING.0.lock().unwrap_or_else(PoisonError::into_inner) += 1; Writing } }
impl Drop for Writing { fn drop(&mut self) { *WRITING.0.lock().unwrap_or_else(PoisonError::into_inner) -= 1; WRITING.1.notify_all(); } }

/// Dans sa fenêtre, si elle est déjà ouverte.
pub fn open(path: &Path) {
    if let Some(v) = of(path).iter().find(|v| !v.closed.get()) { ui::raise(v.ui.window()); return; }
    let v = Viewer::new(path);
    VIEWERS.with_borrow_mut(|all| all.push(v.clone()));
    ui::open(&v.ui);
    v.ui.invoke_take_keys();
    ui::spawn(async move {
        if let Some(h) = ui::handle(&v.ui).await && let Some(d) = screens::of(h) { surface::center(h, screens::work_area(&d).unwrap_or(d.bounds)); }
        v.load().await;
    });
}
/// Ferme la fenêtre qui lit cette vidéo ; faux si un export la lit encore.
pub fn let_go(path: &Path) -> bool { let all = of(path); if all.iter().any(|v| v.export.borrow().is_some()) { return false; } for v in all { v.close(); } true }
pub fn is_exporting() -> bool { VIEWERS.with_borrow(|v| v.iter().any(|v| v.export.borrow().is_some())) }
/// CROW se ferme : les exports s'arrêtent et effacent leur fichier de travail. Les lecteurs aussi : ensuite, Windows arrête leurs fils, et les attendre planterait.
pub fn finish() {
    VIEWERS.with_borrow(|all| for v in all {
        if let Some(stop) = &*v.export.borrow() { stop.store(true, Relaxed); }
        drop(v.player.take());
    });
    let _ = WRITING.1.wait_timeout_while(WRITING.0.lock().unwrap_or_else(PoisonError::into_inner), Duration::from_secs(3), |n| *n > 0);
}

impl Viewer {
    fn new(path: &Path) -> Rc<Viewer> {
        let ui = ui::make(ui::Style::default(), VideoWindow::new);
        ui::dress(&ui);
        ui.set_heading(format!("{} – {}", name_of(path), strings::APP_NAME).into());
        let me = Rc::new(Viewer { path: path.to_owned(), ui, open: RefCell::default(), player: RefCell::default(), playing: Cell::default(), gesture: Cell::default(), export: RefCell::default(), saved: RefCell::default(), closed: Cell::default() });
        me.listen();
        me.refresh(false);
        me
    }

    fn listen(self: &Rc<Self>) {
        macro_rules! on { ($event:ident, |$me:ident $(, $p:ident)*| $act:expr) => {{ let weak = Rc::downgrade(self); self.ui.$event(move |$($p),*| if let Some($me) = weak.upgrade() { $act }); }}; }
        on!(on_laid_out, |me| { me.resize(); me.draw_line(); });
        on!(on_repaint, |me| me.draw_line());
        on!(on_news, |me| me.look());
        on!(on_play, |me| me.toggle());
        on!(on_step, |me, by| me.step(by, false));
        on!(on_remove, |me| me.change(VideoSession::remove));
        on!(on_restore, |me| me.change(VideoSession::restore));
        on!(on_undo, |me| me.change(VideoSession::undo));
        on!(on_redo, |me| me.change(VideoSession::redo));
        on!(on_reveal, |me| { let file = me.saved.borrow().clone(); shell::reveal(file.as_deref().unwrap_or(&me.path)); });
        on!(on_stop, |me| if let Some(stop) = &*me.export.borrow() { stop.store(true, Relaxed); });
        on!(on_gif, |me, x, y| me.choose_gif(x, y));
        on!(on_export, |me| me.save_as());
        on!(on_save, |me| me.save_cut());
        on!(on_down, |me, x, y, shift| me.press(x as f64, y as f64, shift));
        on!(on_moved, |me, x, y, pressed| me.drag(x as f64, y as f64, pressed));
        on!(on_up, |me| me.release());
        on!(on_twice, |me, x| me.select_removed(x as f64));
        let weak = Rc::downgrade(self);
        self.ui.on_key(move |key, shift, control| weak.upgrade().is_some_and(|me| me.act(&key, shift, control)));
        let weak = Rc::downgrade(self);
        self.ui.window().on_close_requested(move || { if let Some(me) = weak.upgrade() { ui::later(move || me.close()); } CloseRequestResponse::HideWindow });
    }

    async fn load(self: &Rc<Self>) {
        let path = self.path.clone();
        match ui::job(move || system::reader::about(&path)).await {
            Err(e) => { log::error("Ouverture d'une vidéo", &e); self.say(strings::VIDEO_UNREADABLE); }
            Ok(_) if self.closed.get() => return,
            Ok(video) => {
                let weak = self.ui.as_weak();
                let player = system::player::Player::open(video.clone(), self.place(), names::TEST.is_some(), move || { let _ = weak.upgrade_in_event_loop(|ui| ui.invoke_news()); });
                self.player.replace(Some(player));
                self.open.replace(Some((video.clone(), VideoSession::new(video.frames))));
            }
        }
        self.refresh(false);
    }

    /// Un export en cours va à son terme, puis une notification le dit.
    fn close(&self) {
        let _ = self.ui.hide();
        if self.closed.replace(true) { return; }
        self.player.take(); // rend le fichier et la mémoire graphique
        self.ui.set_picture(Default::default());
        if self.export.borrow().is_none() { self.forget(); }
    }
    fn forget(&self) { VIEWERS.with_borrow_mut(|all| all.retain(|v| !std::ptr::eq(&**v, self))); }

    // --- Image ---

    /// Ce que la fenêtre offre à l'image, en pixels.
    fn place(&self) -> (i32, i32) { let s = self.ui.window().scale_factor(); ((self.ui.get_host_width() * s) as i32, (self.ui.get_host_height() * s) as i32) }
    fn resize(&self) { if let Some(p) = &*self.player.borrow() { let (w, h) = self.place(); p.resize(w, h); } }

    /// Le lecteur a une image, avance, ou s'arrête.
    fn look(&self) {
        let Some(news) = self.player.borrow().as_ref().map(Player::take) else { return };
        if let Some(p) = news.picture { self.ui.set_picture(slint::Image::from_rgba8_premultiplied(slint::SharedPixelBuffer::clone_from_slice(&p.pixels, p.width as u32, p.height as u32))); }
        if news.failed { self.playing.set(false); self.say(strings::VIDEO_UNREADABLE); self.refresh(false); return; }
        if !self.playing.get() || news.at.is_none() && !news.ended { return; }
        if news.ended { self.playing.set(false); }
        if let Some((_, s)) = &mut *self.open.borrow_mut() { let at = news.at.unwrap_or(s.cut().span().to); s.follow(at); }
        self.refresh(false);
    }

    fn draw_line(&self) {
        let Some((line, scale)) = self.line() else { return };
        if let Some((_, s)) = &*self.open.borrow() { self.ui.set_line(line.draw(s, scale, &ui::palette())); }
    }
    fn line(&self) -> Option<(Timeline, f64)> { Some((Timeline { width: self.ui.get_line_width() as f64, frames: self.open.borrow().as_ref()?.0.frames }, self.ui.window().scale_factor() as f64)) }

    /// Montre l'image du repère ; à la fin, la dernière.
    fn show(&self, holding: bool) {
        if let (Some((_, s)), Some(p)) = (&*self.open.borrow(), &*self.player.borrow()) {
            let end = s.position() == s.cut().span().to || s.position() == s.frames();
            p.show(if end { s.position() - 1 } else { s.position() });
        }
        self.refresh(holding);
    }

    /// `holding` : la souris tient encore la ligne de temps.
    fn refresh(&self, holding: bool) {
        self.draw_line();
        let (ui, busy, playing) = (&self.ui, self.export.borrow().is_some(), self.playing.get());
        ui.set_busy(busy);
        ui.set_playing(playing);
        let open = self.open.borrow();
        ui.set_ready(open.is_some());
        let Some((video, s)) = &*open else { return };
        let (kept, time) = (s.cut().kept_frames(), |count| clock(video.time_of(count)));
        let cut = kept < s.frames();
        ui.set_is_cut(cut);
        ui.set_cut_tip(if cut { format!("{} (Ctrl+S)\n{}", strings::VIDEO_SAVE_CUT_TIP, strings::format(strings::VIDEO_LAST_EXPORT, &[&describe(&last(video), video)])) } else { strings::VIDEO_SAVE_CUT_FIRST.to_owned() }.into());
        ui.set_can_remove(s.can_remove());
        ui.set_can_restore(s.restorable().is_some());
        ui.set_can_undo(s.can_undo());
        ui.set_can_redo(s.can_redo());
        let (at, length) = (time(s.position()), match s.selection() {
            Some(r) => strings::format(strings::VIDEO_SELECTED, &[&time(r.count())]),
            None if cut => strings::format(strings::VIDEO_KEPT, &[&time(kept), &time(s.frames())]),
            None => strings::format(strings::VIDEO_LENGTH, &[&time(s.frames())]),
        });
        if !holding && !playing { ui.set_said(format!("{at}, {length}").into()); } // un lecteur d'écran lirait tout ce qui défile
        ui.set_time(at.into());
        ui.set_length_text(length.into());
    }
    fn say(&self, text: &str) { self.ui.set_message(text.into()); }

    // --- Lecture et découpe ---

    fn with(&self, act: impl FnOnce(&mut VideoSession)) -> bool { let mut open = self.open.borrow_mut(); let Some((_, s)) = &mut *open else { return false }; act(s); true }
    fn halt(&self) { self.playing.set(false); } // l'image demandée ensuite arrête la lecture

    fn toggle(&self) {
        if self.playing.get() { self.halt(); self.show(false); return; }
        let Some((_, s)) = &mut *self.open.borrow_mut() else { return };
        let from = s.cut().next_kept(s.position()).unwrap_or(s.cut().span().from);
        s.follow(from);
        if let Some(p) = &*self.player.borrow() { p.play(s.cut(), from); self.playing.set(true); }
    }
    fn change(&self, what: impl FnOnce(&mut VideoSession)) { self.halt(); if self.with(what) { self.show(false); } }
    fn step(&self, frames: i32, extend: bool) { self.change(|s| s.move_to(s.position() + frames, extend)); }

    /// Ce que fait une touche ; faux si elle ne sert pas ici.
    fn act(self: &Rc<Self>, key: &str, shift: bool, control: bool) -> bool {
        let Some((second, place, count, selected)) = self.open.borrow().as_ref().map(|(v, s)| (v.fps, s.position(), s.frames(), s.selection().is_some())) else { return false };
        let step = if control { second } else { 1 };
        let is = |k: Key| key.chars().eq([char::from(k)]);
        match key.to_lowercase().as_str() {
            " " => { self.toggle(); self.refresh(false); }
            _ if is(Key::LeftArrow) => self.step(-step, shift),
            _ if is(Key::RightArrow) => self.step(step, shift),
            _ if is(Key::Home) => self.step(-place, shift),
            _ if is(Key::End) => self.step(count - place, shift),
            _ if is(Key::Delete) || is(Key::Backspace) => self.change(VideoSession::remove),
            _ if is(Key::Escape) && selected => self.step(0, false),
            "z" if control => self.change(VideoSession::undo),
            "y" if control => self.change(VideoSession::redo),
            "s" if control => self.save_cut(),
            "e" if control => self.save_as(),
            _ => return false,
        }
        true
    }

    fn press(&self, x: f64, y: f64, shift: bool) {
        let Some((line, _)) = self.line() else { return };
        self.halt();
        let mut trim = None;
        self.with(|s| { trim = line.handle_at(s.cut().span(), x, y); if trim.is_some() { s.grab(); } else { s.move_to(line.frame_at(x), shift); } });
        self.gesture.set(Some(Gesture { trim, from: x, dragged: false }));
        self.show(true);
    }
    fn drag(&self, x: f64, y: f64, pressed: bool) {
        let Some((line, _)) = self.line() else { return };
        let Some(g) = self.gesture.get().filter(|_| pressed) else { self.with(|s| self.ui.set_on_handle(line.handle_at(s.cut().span(), x, y).is_some())); return };
        if !g.dragged && (x - g.from).abs() < DRAG { return; }
        self.gesture.set(Some(Gesture { dragged: true, ..g }));
        self.with(|s| match g.trim { Some(start) => s.trim(start, line.edge_at(x, start)), None => s.move_to(line.frame_at(x), true) });
        self.show(true);
    }
    fn release(&self) { if self.gesture.take().is_some() { self.with(VideoSession::release); self.show(false); } }
    /// Double clic : tout le passage retiré.
    fn select_removed(&self, x: f64) {
        let Some((line, _)) = self.line() else { return };
        self.change(|s| if let Some(r) = s.cut().removed().iter().find(|r| r.contains(line.frame_at(x))).copied() { s.move_to(r.from, false); s.move_to(r.to, true); });
    }

    // --- Export ---

    /// En un geste, avec les derniers réglages ; s'ils ne conviennent pas à cette vidéo, la fenêtre d'export le dit.
    fn save_cut(self: &Rc<Self>) {
        let Some((o, fits)) = self.open.borrow().as_ref().filter(|(_, s)| s.cut().kept_frames() < s.frames()).map(|(v, s)| { let o = last(v); (o, o.fits(v, s.cut().kept_frames())) }) else { return };
        if fits { self.export(o); } else { self.save_as(); }
    }

    fn choose_gif(self: &Rc<Self>, x: f32, y: f32) {
        let (at, scale) = (ui::origin(self.ui.window()), self.ui.window().scale_factor());
        ui::menu_above([GifSize::Small, GifSize::Normal, GifSize::Large].into_iter().map(|size| {
            let ((gif_width, gif_fps), weak) = (size.of(), Rc::downgrade(self));
            let text = match size { GifSize::Small => strings::GIF_SMALL, GifSize::Normal => strings::GIF_NORMAL, GifSize::Large => strings::GIF_LARGE };
            Entry::new(strings::format(text, &[&gif_width, &gif_fps]), move || if let Some(me) = weak.upgrade() { me.export(VideoExportOptions { format: VideoFormat::Gif, gif_width, gif_fps, ..Default::default() }); })
        }).collect(), (at.x + (x * scale) as i32, at.y + (y * scale) as i32));
    }

    fn save_as(self: &Rc<Self>) {
        if self.export.borrow().is_some() { return; }
        let Some((video, cut)) = self.open.borrow().as_ref().map(|(v, s)| (v.clone(), s.cut().clone())) else { return };
        if self.playing.get() { self.halt(); self.show(false); }
        let (me, now) = (self.clone(), app().settings.borrow().video_export.map(|o| o.sane()).unwrap_or_default());
        ui::spawn(async move {
            let Some(chosen) = export::choose(ui::handle_of(me.ui.window()).unwrap_or(0), video, cut, now).await else { return };
            app().change(|s| s.video_export = Some(chosen));
            me.export(chosen);
        });
    }

    fn export(self: &Rc<Self>, options: VideoExportOptions) {
        if self.export.borrow().is_some() { return; }
        let Some((video, cut)) = self.open.borrow().as_ref().map(|(v, s)| (v.clone(), s.cut().clone())) else { return };
        if self.playing.get() { self.halt(); self.show(false); }
        let suffix = if !options.is_film() { "" } else if cut.kept_frames() < cut.frames() { "_coupée" } else { "_exportée" };
        let mut base = self.path.with_extension("").into_os_string();
        base.push(suffix);
        let to = lost::unused(Path::new(&base), options.extension());
        let stop = Arc::new(AtomicBool::new(false));
        self.export.replace(Some(stop.clone()));
        self.ui.set_progress(0.0);
        let heavy = options.format == VideoFormat::Gif && video.seconds_of(cut.kept_frames()) > LONG_GIF;
        self.say(if heavy { strings::VIDEO_SAVING_LONG_GIF.to_owned() } else { strings::format(strings::VIDEO_SAVING, &[&name_of(&to)]) }.as_str());
        self.refresh(false);
        let me = self.clone();
        ui::spawn(async move { me.write(video, cut, to, options, stop).await; });
    }

    async fn write(self: &Rc<Self>, video: VideoInfo, cut: VideoCut, to: PathBuf, options: VideoExportOptions, stop: Arc<AtomicBool>) {
        let (path, weak, writing) = (to.clone(), self.ui.as_weak(), Writing::new());
        let done = ui::job(move || {
            let (_writing, mut shown) = (writing, -1);
            system::export::to(&video, &cut, &path, &options, &mut |p| {
                if (p * 200.0) as i32 == shown { return; }
                shown = (p * 200.0) as i32;
                let _ = weak.upgrade_in_event_loop(move |ui| ui.set_progress(p as f32));
            }, &stop)
        }).await;
        self.export.take();
        let told = match done {
            Ok(()) => {
                let told = strings::format(strings::VIDEO_EXPORTED, &[&name_of(&to), &size(std::fs::metadata(&to).map_or(0, |m| m.len()))]);
                if self.closed.get() { app().tell_about(strings::VIDEO_EXPORTED_TITLE, &told, &to); }
                self.saved.replace(Some(to));
                told
            }
            Err(ExportError::Failed(e)) if e.kind() == std::io::ErrorKind::Interrupted => strings::VIDEO_EXPORT_STOPPED.to_owned(),
            Err(e) => {
                let told = match &e {
                    ExportError::Failed(e) => { log::error("Export d'une vidéo", e); if lost::is_full(e) { strings::VIDEO_EXPORT_FULL } else { strings::VIDEO_EXPORT_FAILED } }
                    _ => { log::info("Export d'une vidéo : taille voulue hors d'atteinte"); if options.has_limit() { strings::EXPORT_HEAVY } else { strings::VIDEO_EXPORT_FAILED } }
                };
                if self.closed.get() { app().tell_about(strings::VIDEO_EXPORT_FAILED_TITLE, told, &self.path); }
                told.to_owned()
            }
        };
        if self.closed.get() { self.forget(); } else { self.say(&told); self.refresh(false); }
    }
}

/// Réglages du dernier export ; avant le premier, la qualité de l'enregistrement.
fn last(video: &VideoInfo) -> VideoExportOptions {
    let app = app();
    let s = app.settings.borrow();
    s.video_export.map_or_else(|| VideoExportOptions { mode: RateMode::Bitrate, megabits: bitrate(video.width & !1, video.height & !1, video.fps, s.video_quality) as f64 / 1e6, ..Default::default() }, |o| o.sane())
}
