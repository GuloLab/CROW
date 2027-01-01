//! Fenêtre de CROW : chaque mode capture aussitôt, et l'historique est rangé par jour.
use crate::{app::{self, app}, film, history::{History, Only}, overlay::bars::DELAYS, settings, template, ui::{self, Aim, Captures, Choice, Entry, HomeWindow}, windows::{is_wayland, screens, shell, titlebar::{self, Said, Titlebar}}};
use crow_core::{PixelRect, hotkey::HotkeyAction, log, picture_import, recent, selection::{CaptureKind, CaptureRequest, CaptureUse}, strings, templates};
use slint::{ComponentHandle, winit_030::{EventResult, WinitWindowAccessor, winit::event::WindowEvent}};
use std::{cell::{Cell, OnceCell, RefCell}, path::{Path, PathBuf}, rc::{Rc, Weak}};

const SHARE: f64 = 0.8; // part de l'écran au-delà de laquelle l'historique défile
const WIDTH: f64 = 960.0;
const LEAST: f64 = 420.0; // avec l'historique
const MAX_QUERY: usize = 200;

struct Home {
    ui: HomeWindow,
    history: OnceCell<Rc<History>>,
    bar: OnceCell<Rc<Titlebar>>,
    read: Cell<bool>, // l'historique a été lu une fois
    chosen: Cell<bool>, // hauteur réglée à la main : gardée tant que l'historique reste montré
    placed: Cell<bool>, // centrée sur sa première hauteur, elle ne bouge plus que pour rester à l'écran
    moving: Cell<Option<i32>>, // hauteur au début d'un geste sur la fenêtre ; -1 : elle était ancrée
    searched: Cell<bool>,
}

thread_local!(static HOME: RefCell<Option<Rc<Home>>> = const { RefCell::new(None) });
fn home() -> Option<Rc<Home>> { HOME.with_borrow(Clone::clone) }

/// `history` : afficher l'historique des captures, même s'il était masqué.
pub fn show(history: bool) {
    let old = home();
    let h = old.clone().unwrap_or_else(Home::new);
    if history { h.show_history(true); h.pick_tab(false); } // le temps de cette ouverture : seul son bouton change le réglage
    if old.is_some() { ui::raise(h.ui.window()); }
}
/// Une vidéo commence, s'arrête ou se met en pause.
pub fn follow_film() { if let Some(h) = home() { h.follow(); } }

fn many(count: usize, one: &str, many: &str) -> Option<String> { match count { 0 => None, 1 => Some(one.into()), _ => Some(strings::format(many, &[&count])) } }

impl Home {
    fn new() -> Rc<Home> {
        let ui = ui::make(ui::Style::default(), HomeWindow::new);
        ui::dress(&ui);
        ui.set_framed(titlebar::FRAMED);
        ui.window().set_position(slint::PhysicalPosition::new(-32000, -32000)); // elle vient à l'écran une fois sa taille connue
        let h = Rc::new(Home { ui, history: OnceCell::new(), bar: OnceCell::new(), read: Cell::new(false), chosen: Cell::new(false), placed: Cell::new(false), moving: Cell::new(None), searched: Cell::new(false) });
        HOME.set(Some(h.clone()));
        h.ui.set_delays(Rc::new(slint::VecModel::from(DELAYS.map(|s| slint::SharedString::from(if s == 0 { strings::DELAY_NONE.to_owned() } else { strings::format(strings::DELAY_SECONDS, &[&s]) })).to_vec())).into());
        h.listen();
        let (said, counted) = (Rc::downgrade(&h), Rc::downgrade(&h));
        let _ = h.history.set(History::attach(&h.ui, true, |path| app().open_project(path, None), move |text| if let Some(h) = said.upgrade() { h.say(text); }, move || if let Some(h) = counted.upgrade() { h.count(); }));
        let (shown, film) = { let a = app(); let s = a.settings.borrow(); (s.show_days, s.video_tab) };
        h.ui.set_shown(shown);
        h.show_tab(film);
        h.follow();
        ui::open(&h.ui);
        let me = Rc::downgrade(&h);
        ui::spawn(async move {
            let Some(h) = me.upgrade() else { return };
            let Some(handle) = ui::handle(&h.ui).await else { return };
            let bar = Titlebar::attach(handle, (WIDTH, 0.0), { let me = me.clone(); move |said| if let Some(h) = me.upgrade() { h.hear(said); } });
            bar.clickable.set((h.ui.get_tabs_left() as f64, h.ui.get_tabs_right() as f64));
            let _ = h.bar.set(bar);
            h.ui.invoke_take_keys();
            h.fit();
        });
        h
    }

    fn history(&self) -> &Rc<History> { self.history.get().expect("historique") }
    fn handle(&self) -> isize { ui::handle_of(self.ui.window()).unwrap_or(0) }
    fn say(&self, text: &str) { self.ui.set_message(text.into()); }

    /// Les boutons tiennent la fenêtre faiblement : fermée, elle est détruite et rend sa mémoire.
    fn on<A>(self: &Rc<Self>, act: impl Fn(&Rc<Home>, A) + 'static) -> impl Fn(A) + 'static { let me: Weak<Home> = Rc::downgrade(self); move |a| if let Some(h) = me.upgrade() { act(&h, a); } }

    fn listen(self: &Rc<Self>) {
        let ui = &self.ui;
        ui.on_picked_tab(self.on(|h, film| h.pick_tab(film)));
        ui.on_capture(self.on(|h, aim| h.capture(aim)));
        ui.on_toggled(self.on(|h, choice| h.toggle(choice)));
        ui.on_copied(self.on(|_, on| { app().change(|s| s.copy_after_capture = on); }));
        ui.on_searched(self.on(|h, text: slint::SharedString| {
            let words: String = text.trim().chars().take(MAX_QUERY).collect();
            h.searched.set(!words.is_empty());
            h.history().set_query(&words);
        }));
        let act = |act: fn(&Rc<Home>)| { let run = self.on(move |h, ()| act(h)); move || run(()) };
        ui.on_settings(act(|_| app().show_settings(false)));
        ui.on_history(act(|h| { let shown = !h.ui.get_shown(); app().change(|s| s.show_days = shown); h.show_history(shown); }));
        ui.on_resized(act(|h| h.fit()));
        ui.on_canvas(act(|_| app().new_image(templates::blank(1600, 900))));
        ui.on_paste(act(|h| h.add(None)));
        ui.on_folder(act(|h| { let a = app(); if !shell::open_folder(if h.ui.get_film() { &a.paths.videos } else { &a.paths.library }) { h.say(strings::OPEN_UNREACHABLE); } })); // celui des vidéos n'existe pas avant la première
        ui.on_video(act(|h| h.pick(strings::VIDEO_FILTER, "*.mp4".into(), Some(app().paths.videos.clone()), |_, path| app().open_project(&path, None))));
        let fresh = self.on(|h, (x, y)| h.offer(x, y));
        ui.on_fresh(move |x, y| fresh((x, y)));
        ui.window().on_close_requested(|| { HOME.take(); slint::CloseRequestResponse::HideWindow });
        let me = Rc::downgrade(self);
        ui.window().on_winit_window_event(move |_, event| {
            let Some(h) = me.upgrade() else { return EventResult::Propagate };
            match event {
                WindowEvent::Focused(on) => { h.ui.set_active(*on); if *on { h.follow(); } else { h.say(""); } }
                WindowEvent::Resized(_) => { let zoomed = h.ui.window().is_maximized(); if zoomed != h.ui.get_zoomed() { h.ui.set_zoomed(zoomed); let me = Rc::downgrade(&h); ui::later(move || if let Some(h) = me.upgrade() { h.fit(); }); } }
                WindowEvent::DroppedFile(path) => h.drop(path.clone()),
                _ => {}
            }
            EventResult::Propagate
        });
    }

    // --- Onglets et options ---

    fn pick_tab(&self, film: bool) {
        if film == self.ui.get_film() { return; }
        app().change(|s| s.video_tab = film);
        self.show_tab(film);
        self.follow();
    }
    fn show_tab(&self, film: bool) { self.ui.set_film(film); self.say(""); self.history().set_only(if film { Only::Videos } else { Only::Captures }); }

    /// Choix qui ont pu changer ailleurs, vidéo en cours ou non, et jours : « Aujourd'hui » ne l'est plus après minuit.
    fn follow(&self) {
        let (ui, a) = (&self.ui, app());
        let s = a.settings.borrow();
        let (film, stop) = (ui.get_film(), ui.get_film() && film::is_filming());
        let key = |action| s.hotkey_of(action).map(settings::label);
        ui.set_stop(stop);
        ui.set_plain(ui::palette().contrast);
        ui.set_copy(s.copy_after_capture);
        ui.set_zone_hint(key(if film { HotkeyAction::Record } else { HotkeyAction::Capture }).unwrap_or_else(|| if stop { String::new() } else { strings::MODE_ZONE_HINT.into() }).into());
        ui.set_last_hint(if film { None } else { key(HotkeyAction::LastRegion) }.unwrap_or_else(|| strings::MODE_LAST_HINT.into()).into());
        ui.set_pointer(s.show_pointer || film && s.show_clicks);
        ui.set_sound(s.record_sound);
        ui.set_microphone(s.record_microphone);
        ui.set_webcam(s.show_webcam);
        ui.set_clicks(s.show_clicks);
        ui.set_keys(s.show_keys);
        drop(s);
        self.history().arrange();
    }

    /// Les mêmes choix que dans le sélecteur et les réglages. Rien ne s'allume : seule la présence d'un micro ou d'une webcam est lue.
    fn toggle(self: &Rc<Self>, choice: Choice) {
        if choice == Choice::Pointer && self.ui.get_film() && app().settings.borrow().show_clicks { self.say(strings::POINTER_WITH_CLICKS); return; }
        if is_wayland() && matches!(choice, Choice::Clicks | Choice::Keys) { self.say(strings::DESK_NO_MARKS); return; }
        app().change(|s| { let one = match choice { Choice::Pointer => &mut s.show_pointer, Choice::Sound => &mut s.record_sound, Choice::Microphone => &mut s.record_microphone, Choice::Webcam => &mut s.show_webcam, Choice::Clicks => &mut s.show_clicks, Choice::Keys => &mut s.show_keys }; *one = !*one; });
        self.follow();
        self.say("");
        let (me, a) = (self.clone(), app());
        let s = a.settings.borrow();
        if choice == Choice::Microphone && s.record_microphone { ui::spawn(async move { if !ui::job(film::has_microphone).await { me.say(strings::MICROPHONE_NONE); } }); }
        else if choice == Choice::Webcam && s.show_webcam { ui::spawn(async move { if !ui::job(film::has_webcam).await { me.say(strings::WEBCAM_NONE); } }); }
    }

    fn capture(&self, aim: Aim) {
        let film = self.ui.get_film();
        if aim == Aim::Zone && film && film::is_filming() { app().record(); return; }
        let kind = match aim { Aim::Zone | Aim::Page => CaptureKind::Zone, Aim::Screen => CaptureKind::Screen, Aim::All => CaptureKind::AllScreens, Aim::Last => CaptureKind::LastZone };
        let usage = if aim == Aim::Page { CaptureUse::Scroll } else if film { CaptureUse::Video } else { CaptureUse::Photo };
        app().capture(self.handle(), CaptureRequest { kind, usage, ..Default::default() }, DELAYS[self.ui.get_delay() as usize]);
    }

    // --- Nouveau ---

    fn offer(self: &Rc<Self>, x: f32, y: f32) {
        let (origin, scale) = (ui::origin(self.ui.window()), ui::scale(self.ui.window()) as f32);
        let act = |act: fn(&Rc<Home>)| { let run = self.on(move |h, ()| act(h)); move || run(()) };
        ui::menu(vec![
            Entry::new(strings::NEW_CANVAS, act(|h| h.ui.invoke_canvas())).hint("Ctrl+N"),
            Entry::new(strings::NEW_PASTE, act(|h| h.add(None))).hint("Ctrl+V"),
            Entry::new(strings::NEW_FILE, act(|h| h.pick(strings::PICTURE_FILTER, picture_import::kinds(), None, |h, path| h.add(Some(path))))),
            Entry::line(),
            Entry::new(strings::NEW_TEMPLATE, act(|h| template::open(h.handle()))).tip(strings::NEW_TEMPLATE_TIP),
            Entry::new(strings::NEW_GUIDE, act(|h| if is_wayland() { h.say(strings::DESK_NO_GUIDE) } else { app().record_steps(h.handle(), None) })).tip(strings::NEW_GUIDE_TIP),
        ], (origin.x + (x * scale) as i32, origin.y + (y * scale) as i32));
    }

    /// Demande un fichier, sans arrêter le reste de CROW.
    fn pick(self: &Rc<Self>, name: &str, kinds: String, folder: Option<PathBuf>, act: fn(&Rc<Home>, PathBuf)) {
        let (me, owner, filters) = (self.clone(), self.handle(), [(name.to_owned(), kinds)]);
        ui::spawn(async move { if let Some(path) = ui::job(move || { shell::start(); shell::pick_open(owner, &filters, folder.as_deref()) }).await { act(&me, path); } });
    }

    /// Ouvre comme une capture cette image, ou celle du presse-papiers.
    fn add(self: &Rc<Self>, path: Option<PathBuf>) {
        let me = self.clone();
        ui::spawn(async move {
            match ui::job(move || match path { Some(path) => app::open_picture(&path, picture_import::WHOLE).map(Some), None => app::pasted(picture_import::WHOLE) }).await {
                Ok(Some(image)) => app().new_image(image),
                Ok(None) => me.say(strings::PICTURE_NONE),
                Err(e) => { log::error("Nouvelle image", &e); me.say(app::why_not_added(&e)); }
            }
        });
    }

    fn drop(self: &Rc<Self>, path: PathBuf) {
        if path.starts_with(&app().paths.temp) { return; } // une vignette de l'historique, relâchée sur sa propre fenêtre
        if is_project(&path) { app().open_project(&path, None); } else if picture_import::is_picture(&path) { self.add(Some(path)); }
    }

    // --- Historique et taille ---

    fn count(self: &Rc<Self>) {
        let (captures, videos) = self.history().counts();
        self.ui.set_count([many(captures, strings::HISTORY_ONE, strings::HISTORY_COUNT), many(videos, strings::VIDEO_ONE, strings::VIDEO_COUNT)].into_iter().flatten().collect::<Vec<_>>().join(", ").into());
        self.read.set(true);
        self.fit();
    }

    /// Masqué, il reste là sans hauteur : le nombre de captures continue de suivre le dossier.
    fn show_history(&self, shown: bool) {
        if shown == self.ui.get_shown() { return; }
        self.chosen.set(false);
        self.ui.set_shown(shown);
        if !shown { let width = self.ui.window().size().to_logical(self.ui.window().scale_factor()).width; self.ui.global::<Captures>().invoke_look(width, 0.0); }
        self.fit();
    }

    fn hear(&self, said: Said) {
        match said {
            Said::Button(over, down) => { self.ui.set_over(over); self.ui.set_down(down); }
            Said::Moving(true) => { self.placed.set(true); let free = titlebar::is_free(self.handle()); self.moving.set(Some(if free { titlebar::place(self.handle()).map_or(-1, |r| r.height) } else { -1 })); } // quitter un bord n'est pas choisir une hauteur
            Said::Moving(false) => {
                let (before, now) = (self.moving.take(), titlebar::place(self.handle()));
                if before.is_some_and(|b| b >= 0 && now.is_some_and(|r| r.height != b)) && self.ui.get_shown() && titlebar::is_free(self.handle()) { self.chosen.set(true); }
                self.fit(); // en largeur seule, la hauteur continue de suivre
            }
        }
    }

    /// Hauteur de la fenêtre selon l'historique, jusqu'à une part de l'écran. Agrandie, ancrée à un bord ou réglée à la main, elle garde la sienne.
    fn fit(&self) {
        let (handle, shown, c) = (self.handle(), self.ui.get_shown(), self.ui.global::<Captures>());
        let Some(bar) = self.bar.get() else { return };
        bar.least.set((WIDTH, if shown { LEAST } else { 0.0 }));
        if !self.read.get() || self.moving.get().is_some() || !titlebar::is_free(handle) || shown && (self.chosen.get() || self.searched.get()) { return; } // une recherche ne fait pas sauter la fenêtre à chaque lettre
        if shown && c.get_count() > 0 && c.get_content() <= 0.0 { return; } // ses rangées ne sont pas encore faites
        let first = !self.placed.replace(true);
        let (Some(now), Some(d)) = (titlebar::place(handle), if first { screens::under_pointer() } else { screens::of(handle) }) else { return };
        let area = screens::work_area(&d).unwrap_or(d.bounds);
        let border = now.height - titlebar::inside(handle); // Slint ne connaît la taille qu'un instant plus tard
        let height = ((self.ui.get_wanted() as f64 * d.scale).ceil() as i32 + border).min((area.height as f64 * SHARE) as i32).max(if shown { (LEAST * d.scale) as i32 } else { 0 });
        let width = if first { ((WIDTH * d.scale) as i32).min(area.width) } else { now.width };
        let r = if first { PixelRect::new(area.x + (area.width - width) / 2, area.y + (area.height - height) / 2, width, height) }
            else { PixelRect::new(now.x, if now.y + height > area.bottom() { (area.bottom() - height).max(area.y) } else { now.y }, width, height) };
        if r == now { return; }
        for _ in 0..if first { 2 } else { 1 } { titlebar::put(handle, r); } // deux fois : changer d'écran peut changer l'échelle, et la fenêtre est alors redimensionnée
    }
}

fn is_project(path: &Path) -> bool { path.extension().is_some_and(|e| e.eq_ignore_ascii_case(&recent::EXTENSION[1..])) }
