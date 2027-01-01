//! Le programme : réglages, icône, raccourcis, et ce que devient chaque capture.
use crate::{Ask, editor::{self, Editor}, film, frozen::Issue, guide, history, home, names, overlay::{bars::{self, Asking, Countdown, Scrolling, Steps}, draw, frame::Frame, pin, selector::{RecordTarget, Selector, Shot}}, settings, ui::{self, Entry}, video, windows::{capture, clipboard, drag, elements, film as desk, foreground, hotkeys::{Hotkeys, Signal}, is_wayland, ocr, screens, shell, single, snapshot, tray::{self, Look, Tray, TrayEvent}}};
use crow_core::{Bitmap, Document, Fault, Guid, GuideStep, Moment, command::{self, Command}, export, guides, hotkey::{HotkeyAction, HotkeyResult}, index::CaptureIndex, log, picture_import, project::{self, Project}, recent, render, scroll_capture::{ScrollCapture, ScrollEnd, ScrollState}, selection::{CaptureKind, CaptureRequest, CaptureTarget, CaptureUse}, settings::{Preset, Settings, SettingsState}, shots::StepShot, step_recorder::{self, StepRecorder}, strings};
use std::{cell::{Cell, OnceCell, RefCell}, path::{Path, PathBuf}, rc::Rc, sync::{Arc, atomic::{AtomicBool, Ordering::Relaxed}}, time::{Duration, Instant}};

const FILM_DELAY: u32 = 3; // secondes avant de filmer

pub struct Paths { pub library: PathBuf, pub logs: PathBuf, pub videos: PathBuf, pub images: PathBuf, pub settings: PathBuf, /** Fichiers glissés vers une autre application, qui peut les lire bien après le dépôt : vidé au démarrage seulement. */ pub temp: PathBuf, index: PathBuf }

impl Paths {
    fn new() -> Paths {
        let (data, videos, images) = match &*names::TEST { Some(t) => (t.clone(), t.join("Vidéos"), t.join("Images")), None => (shell::data_folder().join(names::FOLDER), shell::videos().join(names::FOLDER), shell::pictures().join(names::FOLDER)) };
        Paths { library: data.join("Library"), logs: data.join("logs"), temp: data.join("temp"), settings: data.join("settings.json"), index: data.join("index.json"), videos, images }
    }
}

/// Fenêtres de CROW retirées de l'écran le temps d'une capture, et celle qui l'a demandée.
struct Hidden { from: isize, windows: Vec<isize> }

pub struct App {
    pub settings: RefCell<Settings>,
    pub paths: Paths,
    /// Ce que contiennent les captures, pour les retrouver.
    pub index: Arc<CaptureIndex>,
    pub selector: Rc<Selector>,
    hotkeys: OnceCell<Rc<Hotkeys>>,
    tray: OnceCell<Rc<Tray>>,
    told: RefCell<Option<Rc<dyn Fn()>>>, // ce que fait un clic sur la dernière notification
    hidden: RefCell<Option<Hidden>>,
    renewed: RefCell<Option<Rc<Editor>>>, // son image sera remplacée par la capture en cours
    countdown: RefCell<Option<Rc<Countdown>>>,
    planned: RefCell<Option<CaptureRequest>>, // à la fin du compte à rebours
    film_next: Cell<bool>, // une vidéo commence à la fin du compte à rebours
    scroll: RefCell<Option<Arc<ScrollState>>>, // page en cours d'assemblage
    scroll_choice: RefCell<Option<Rc<Asking>>>, // avant elle : par CROW ou à la main
    end_steps: RefCell<Option<Rc<dyn Fn()>>>, // guide en cours
    quitting: Cell<bool>,
}

thread_local!(static APP: OnceCell<Rc<App>> = const { OnceCell::new() });
/// Seulement sur le fil d'interface.
pub fn app() -> Rc<App> { APP.with(|a| a.get().expect("CROW n'est pas démarré").clone()) }

/// Une capture ou une vidéo est en cours : la lecture des images attend.
static BUSY: AtomicBool = AtomicBool::new(false);

pub fn run(ask: Ask, show: single::Event) {
    shell::start();
    Moment::set_local_offset(shell::local_offset);
    let paths = Paths::new();
    log::start(&paths.logs);
    std::panic::set_hook(Box::new(|info| {
        log::info("Erreur imprévue");
        if let Some(at) = info.location() { log::info_numbers("à la ligne", &[at.line() as i64]); }
        #[cfg(debug_assertions)]
        eprintln!("{info}");
    }));
    log::info(concat!("Démarrage ", env!("CROW_VERSION")));
    #[cfg(windows)]
    log::info_numbers("Windows", &shell::version());
    let _ = std::fs::remove_dir_all(&paths.temp);
    let first = !paths.settings.exists();
    let (mut loaded, state) = Settings::load(&paths.settings);
    if names::TRIAL && first && state == SettingsState::Ok { // la version d'essai ne prend aucun raccourci d'elle-même : ce sont ceux de la version installée
        for a in [HotkeyAction::Capture, HotkeyAction::LastRegion, HotkeyAction::Record, HotkeyAction::Draw, HotkeyAction::Pins, HotkeyAction::Pause] { loaded = loaded.with_hotkey(a, None); }
    }
    if let Err(e) = ui::start() { log::error("Fenêtres indisponibles", &e); shell::last_words(strings::APP_NAME, strings::UNEXPECTED_ERROR); return; }
    ui::apply(loaded.theme);
    let app = Rc::new(App {
        index: Arc::new(CaptureIndex::new(&paths.library, &paths.index)), settings: RefCell::new(loaded), paths, selector: Rc::default(), hotkeys: OnceCell::new(), tray: OnceCell::new(), told: RefCell::default(), hidden: RefCell::default(), renewed: RefCell::default(),
        countdown: RefCell::default(), planned: RefCell::default(), film_next: Cell::new(false), scroll: RefCell::default(), scroll_choice: RefCell::default(), end_steps: RefCell::default(), quitting: Cell::new(false),
    });
    APP.with(|a| { let _ = a.set(app.clone()); });
    let _ = app.tray.set(Tray::start(strings::APP_NAME, app_event));
    let _ = app.hotkeys.set(Hotkeys::start(&names::ears(), |action| self::app().act(action), |signal| self::app().signal(signal)));
    app.selector.prepare();
    show.listen(|| ui::post(|| self::app().show_main(false)));
    if let Some((quit, _)) = single::Event::new(&names::quit()) { quit.listen(|| ui::post(|| self::app().quit())); } // l'installeur peut redemander après un refus
    single::listen(&names::open(), |message| ui::post(move || if cfg!(debug_assertions) && names::TEST.is_some() && message.ends_with("panne.crow") { panic!("panne d'essai"); } else if command::is(&message) { self::app().obey(&message) } else { self::app().open_project(Path::new(&message), None) }));
    app.take_hotkeys();
    if state != SettingsState::Ok { app.tell(strings::SETTINGS_RESET_TITLE, if state == SettingsState::Reset { strings::SETTINGS_RESET_TEXT } else { strings::SETTINGS_LOCKED_TEXT }); }
    let lost = recent::interrupted(&app.paths.library);
    let interrupted = !lost.is_empty();
    if interrupted { ui::later(move || self::app().recover(lost)); }
    film::recover();
    ui::after(Duration::from_secs(20), || { self::app().read_captures(); settings::look_for_update(); }); // une fois Windows démarré
    let done = app.settings.borrow().first_run_done;
    let asks = !done && (cfg!(windows) || matches!(ask, Ask::Nothing) && !interrupted); // sous Linux, la question se pose par-dessus la fenêtre de CROW
    match ask {
        Ask::Order(order) => ui::later(move || self::app().obey(&order)),
        Ask::File(path) => ui::later(move || self::app().open_project(&path, None)),
        Ask::Nothing if done || cfg!(not(windows)) => ui::later(|| self::app().show_main(false)),
        Ask::AtStartup => ui::spawn(async {
            for _ in 0..10 { if ui::job(tray::is_there).await { return; } ui::sleep(Duration::from_secs(1)).await; } // la barre du bureau peut venir après CROW
            self::app().show_main(false); // rien d'autre ne montrerait qu'il tourne
        }),
        _ => {}
    }
    if asks { ui::later(settings::first_run); }
    let ended = std::panic::catch_unwind(|| slint::run_event_loop_until_quit().inspect_err(|e| log::error("Fenêtres arrêtées", e)).is_ok());
    if ended.is_err() || CRASHED.load(Relaxed) {
        app.save_all(); // proposés au prochain démarrage
        let _ = std::panic::catch_unwind(film::finish);
        let _ = std::panic::catch_unwind(video::finish);
        app.tray().remove();
        shell::last_words(strings::APP_NAME, strings::UNEXPECTED_ERROR);
        std::process::exit(1);
    }
    log::info("Arrêt");
    app.hotkeys().stop();
    film::finish(); // la vidéo en cours est gardée
    video::finish();
    app.tray().remove();
    std::process::exit(0); // les fils en attente d'un signal ne se terminent pas d'eux-mêmes
}

/// Une erreur imprévue : la boucle d'événements s'arrête, et les éditeurs sont enregistrés.
static CRASHED: AtomicBool = AtomicBool::new(false);
#[cfg(windows)]
pub fn crashed() { CRASHED.store(true, Relaxed); let _ = slint::quit_event_loop(); }

fn app_event(event: TrayEvent) {
    // L'icône peut parler avant que tout soit prêt.
    let Some(app) = APP.with(|a| a.get().cloned()) else { return };
    match event {
        TrayEvent::Clicked => if film::is_filming() { film::stop(); } else { app.run(CaptureRequest::default()); },
        TrayEvent::Menu => app.show_menu(),
        TrayEvent::Told => { let act = app.told.borrow().clone(); if let Some(act) = act { act(); } }
        TrayEvent::Colors => { let theme = app.settings.borrow().theme; ui::later(move || ui::apply(theme)); }
        TrayEvent::Displays => { pin::bring_back(); draw::forget_screens(); }
        TrayEvent::Ending => { log::info("Fin de la session"); app.save_all(); film::finish(); video::finish(); app.tray().remove(); }
    }
}

/// Zone ou fenêtre choisie pour une vidéo.
pub fn film(target: RecordTarget) { let app = app(); ui::spawn(async move { app.film(target).await; }); }
/// L'utilisateur a renoncé, ou l'application d'avant doit retrouver le clavier.
pub fn cancelled() { app().show_hidden(true); }
/// Attente demandée dans le sélecteur, qui se rouvre ensuite.
pub fn later(seconds: u32) { let app = app(); ui::spawn(async move { let usage = app.selector.usage(); if app.wait(CaptureRequest { usage, ..Default::default() }, seconds).await { app.run_planned(); } }); }
/// Une image est prise.
pub fn take(shot: Shot) {
    let app = app();
    match shot.request.usage {
        CaptureUse::Scroll => ui::spawn(async move { app.scroll(shot).await; }),
        CaptureUse::Text => ui::spawn(async move { app.read_text(shot.image).await; }),
        _ => app.edit(shot),
    }
}

/// Raison à donner à l'utilisateur quand une capture ne se lit pas.
pub fn why_unreadable(e: &Fault) -> &'static str { match e { Fault::Newer => strings::OPEN_NEWER, Fault::Damaged(_) => strings::OPEN_DAMAGED, Fault::Io(_) => strings::OPEN_UNREACHABLE } }

impl App {
    pub fn hotkeys(&self) -> &Rc<Hotkeys> { self.hotkeys.get().expect("raccourcis") }
    pub fn tray(&self) -> &Rc<Tray> { self.tray.get().expect("icône") }

    /// Enregistre les réglages. Faux si le fichier n'a pas pu être écrit.
    pub fn update(&self, settings: Settings) -> bool {
        self.settings.replace(settings);
        self.settings.borrow().save(&self.paths.settings).inspect_err(|e| log::error("Réglages non enregistrés", e)).is_ok()
    }
    /// Change un réglage et l'enregistre.
    pub fn change(&self, change: impl FnOnce(&mut Settings)) -> bool { let mut s = self.settings.borrow().clone(); change(&mut s); self.update(s) }

    pub fn tell(&self, title: &str, text: &str) { self.told.take(); self.tray().notify(title, text, false); }
    /// `act` : ce que fait un clic sur la notification.
    pub fn tell_then(&self, title: &str, text: &str, act: impl Fn() + 'static) { self.told.replace(Some(Rc::new(act))); self.tray().notify(title, text, false); }
    pub fn tell_about(&self, title: &str, text: &str, path: &Path) { let path = path.to_owned(); self.told.replace(Some(Rc::new(move || { shell::reveal(&path); }))); self.tray().notify(title, text, true); }

    /// Enregistre tout de suite ce qui est ouvert, l'un après l'autre : une erreur n'empêche pas les suivants.
    fn save_all(&self) {
        let _ = std::panic::catch_unwind(guide::rescue_all); // d'abord : ses textes passent par les éditeurs
        for e in editor::all() { let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| e.rescue())); }
    }

    // --- Raccourcis et icône ---

    fn take_hotkeys(&self) {
        use HotkeyAction::*;
        if is_wayland() { return; } // seul le bureau y donne des raccourcis, par la ligne de commande
        for action in [Capture, LastRegion, Record, Draw, Pins, Pause, Preset1, Preset2, Preset3, Preset4, Preset5] {
            let Some(wanted) = self.settings.borrow().hotkey_of(action) else { continue };
            let result = self.hotkeys().set(action, Some(wanted));
            if result == HotkeyResult::Ok { continue; }
            log::info("Raccourci refusé");
            if result == HotkeyResult::UsedByCrow { continue; } // une action ajoutée depuis : le choix de l'utilisateur passe avant
            self.tell(strings::HOTKEY_START_TITLE, &strings::format(strings::HOTKEY_START_TEXT, &[&settings::label(wanted)]));
        }
    }

    fn act(self: &Rc<Self>, action: HotkeyAction) {
        match action {
            HotkeyAction::Record => self.record(),
            HotkeyAction::Draw => self.draw(),
            HotkeyAction::Pins => pin::toggle_through(),
            HotkeyAction::Pause => film::pause(!film::is_paused()),
            HotkeyAction::Capture => { settings::first_run_received(); self.run(CaptureRequest::default()); }
            HotkeyAction::LastRegion => self.run(CaptureRequest { kind: CaptureKind::LastZone, ..Default::default() }),
            _ => { let preset = action.preset().and_then(|i| self.settings.borrow().presets.get(i).cloned()); if let Some(p) = preset { self.start(&p); } }
        }
    }

    // Session verrouillée : il n'y a plus rien à filmer, et ce qui s'entend ne regarde personne.
    fn signal(&self, signal: Signal) {
        if signal != Signal::Locked { return; }
        if self.film_next.get() && let Some(c) = self.countdown.borrow().clone() { c.end(false); }
        film::pause(true);
    }

    fn show_menu(self: &Rc<Self>) { self.tray().lead(); ui::menu(self.entries(), screens::mouse()); }
    /// Lignes de son menu. Relues à chaque ouverture : les fichiers ont pu changer, même hors de CROW.
    pub fn entries(&self) -> Vec<Entry> {
        // Après la fermeture du menu, pour qu'il ne figure pas dans l'image.
        fn soon(act: impl Fn(&Rc<App>) + 'static) -> impl Fn() { let act = Rc::new(act); move || { let act = act.clone(); ui::after(Duration::from_millis(250), move || act(&app())); } }
        let filming = film::is_filming();
        let mut all = vec![Entry::new(strings::TRAY_CAPTURE, soon(|a| a.run(CaptureRequest::default()))), Entry::new(if filming { strings::TRAY_STOP } else { strings::TRAY_RECORD }, soon(|a| a.record()))];
        if filming { all.push(Entry::new(if film::is_paused() { strings::TRAY_RESUME } else { strings::TRAY_PAUSE }, || film::pause(!film::is_paused()))); }
        all.push(Entry::new(strings::TRAY_DRAW, || app().draw()));
        let presets: Vec<Entry> = self.settings.borrow().presets.iter().map(|p| { let preset = p.clone(); Entry::new(&p.name, soon(move |a| a.start(&preset))).hint(p.hotkey.map(settings::label).unwrap_or_default()) }).collect();
        if !presets.is_empty() { all.push(Entry::group(strings::TRAY_PRESETS, presets)); }
        let mut saved: Vec<Entry> = recent::list(&self.paths.library).into_iter().map(|path| {
            let picture = project::preview(&path).map(|(image, _)| ui::picture(&image)).unwrap_or_default();
            Entry::new(recent::title(&path), move || app().open_project(&path, None)).picture(picture)
        }).collect();
        if saved.is_empty() { saved.push(Entry::off(strings::TRAY_NO_RECENT)); } else { saved.extend([Entry::line(), Entry::new(strings::TRAY_OPEN_FOLDER, || { let a = app(); if !shell::open_folder(&a.paths.library) { a.tell(strings::APP_NAME, strings::OPEN_UNREACHABLE); } })]); }
        all.push(Entry::group(strings::TRAY_RECENT, saved));
        if pin::any() { all.push(Entry::group(strings::TRAY_PINS, vec![Entry::new(strings::PIN_THROUGH, pin::toggle_through).checked(pin::any_through()), Entry::new(strings::PIN_CLOSE_ALL, pin::close_all)])); }
        all.extend([Entry::line(), Entry::new(strings::TRAY_OPEN, || app().show_main(false)), Entry::new(strings::TRAY_SETTINGS, || app().show_settings(false)), Entry::new(strings::TRAY_QUIT, || app().quit())]);
        all
    }

    /// Ni capture, ni défilement, ni guide, ni vidéo en cours.
    #[cfg(not(windows))]
    pub fn is_idle(&self) -> bool { !self.selector.is_open() && self.hidden.borrow().is_none() && self.countdown.borrow().is_none() && self.scroll.borrow().is_none() && self.end_steps.borrow().is_none() && !film::is_filming() }

    /// L'icône suit la vidéo.
    pub fn follow_film(&self) {
        let (look, tip) = if film::is_paused() { (Look::Paused, strings::TRAY_PAUSED) } else if film::is_filming() { (Look::Recording, strings::TRAY_RECORDING) } else { (Look::Rest, strings::APP_NAME) };
        self.tray().set(look, tip);
        home::follow_film();
        for e in editor::all() { e.follow_film(); }
    }

    // --- Captures ---

    /// Capture demandée dans une fenêtre de CROW : elles quittent toutes l'écran d'ici là. Pour les capturer elles-mêmes, il reste le raccourci.
    pub fn capture(self: &Rc<Self>, from: isize, request: CaptureRequest, delay: u32) {
        if self.hidden.borrow().is_some() || self.countdown.borrow().is_some() { return; }
        self.hide_all(from, delay > 0);
        if delay == 0 { self.run(request); return; }
        let app = self.clone();
        ui::spawn(async move { if app.wait(request, delay).await { app.run_planned(); } });
    }

    fn hide_all(&self, from: isize, leave: bool) {
        let windows = ui::opened();
        foreground::hide(&windows, leave);
        self.hidden.replace(Some(Hidden { from, windows }));
    }

    /// Faux si l'utilisateur renonce.
    async fn wait(self: &Rc<Self>, request: CaptureRequest, seconds: u32) -> bool {
        self.planned.replace(Some(request));
        let (countdown, done) = Countdown::start(seconds);
        self.countdown.replace(Some(countdown));
        let capture = done.await.unwrap_or(false);
        self.countdown.take();
        if !capture { self.show_hidden(true); }
        capture
    }
    fn run_planned(self: &Rc<Self>) { if let Some(r) = self.planned.take() { self.run(r); } }

    fn show_hidden(&self, activate: bool) {
        let Some(h) = self.hidden.take() else { return };
        self.renewed.take();
        foreground::show(&h.windows);
        if activate { foreground::take(h.from); }
    }

    /// Exécute une ligne de commande (TRG-07).
    fn obey(self: &Rc<Self>, message: &str) {
        match command::unpack(message) {
            Ok(Command::Preset(name)) => {
                let preset = { let s = self.settings.borrow(); s.presets.iter().find(|p| p.name.to_lowercase() == name.to_lowercase()).or_else(|| s.presets.get(name.parse::<usize>().ok()?.checked_sub(1)?)).cloned() };
                match preset { Some(p) => self.start(&p), None => self.tell(strings::COMMAND_FAILED, &strings::format(strings::COMMAND_NO_PRESET, &[&name])) }
            }
            Ok(Command::Show) => self.show_main(false),
            Ok(Command::Act(action)) => self.act(action),
            Ok(Command::Capture(request, 0)) => self.run(request),
            Ok(Command::Capture(request, delay)) => if self.countdown.borrow().is_none() { let app = self.clone(); ui::spawn(async move { if app.wait(request, delay).await { app.run_planned(); } }); },
            Err(why) => { log::info("Ligne de commande refusée"); self.tell(strings::COMMAND_FAILED, &why); }
        }
    }

    /// Reprend l'image d'une capture ouverte, en gardant ses annotations (CAP-21).
    pub fn renew(self: &Rc<Self>, editor: Rc<Editor>) {
        if self.hidden.borrow().is_some() || self.countdown.borrow().is_some() || self.scroll.borrow().is_some() || self.scroll_choice.borrow().is_some() || self.end_steps.borrow().is_some() { return; }
        let from = editor.handle();
        self.renewed.replace(Some(editor));
        self.capture(from, CaptureRequest::default(), 0);
    }

    /// Filme, ou arrête la vidéo en cours (REC-01).
    pub fn record(self: &Rc<Self>) { if film::is_filming() { film::stop(); } else { self.run(CaptureRequest { usage: CaptureUse::Video, ..Default::default() }); } }
    /// Lance une capture préparée (CAP-16). Une vidéo en cours s'arrête, comme avec son raccourci.
    pub fn start(self: &Rc<Self>, preset: &Preset) { if preset.usage == CaptureUse::Video && film::is_filming() { film::stop(); } else { self.run(preset.request()); } }
    /// Dessine sur l'écran du pointeur (OVL-03) ; sinon rend la souris aux applications en gardant les traits.
    pub fn draw(&self) { if !self.selector.is_open() { draw::toggle(); } } // ses images cacheraient le dessin

    /// Retire un préréglage ; les raccourcis des suivants changent de place avec eux.
    pub fn remove_preset(&self, index: usize) {
        let actions = &HotkeyAction::PRESETS[index..];
        for a in actions { self.hotkeys().set(*a, None); }
        self.change(|s| { s.presets.remove(index); });
        for a in actions { let wanted = self.settings.borrow().hotkey_of(*a); if wanted.is_some() { self.hotkeys().set(*a, wanted); } }
    }

    pub fn run(self: &Rc<Self>, request: CaptureRequest) {
        if let Some(end) = self.end_steps.borrow().clone() { end(); return; } // elle termine aussi un guide
        if let Some(s) = &*self.scroll.borrow() { s.stop(); return; } // la touche de capture termine le défilement
        if let Some(c) = self.scroll_choice.borrow().clone() { c.raise(); return; }
        if let Some(c) = self.countdown.borrow().clone() { self.planned.replace(Some(request)); c.end(true); return; } // un raccourci n'attend pas
        draw::let_through(); // les traits seront dans l'image, la souris est au sélecteur
        let app = self.clone();
        ui::spawn(async move {
            app.follow_busy(true);
            let result = app.selector.open(request).await;
            app.follow_busy(false);
            let Err(e) = result else { return };
            log::error("Capture", &e);
            while !snapshot::desktop_is_shown() { ui::sleep(Duration::from_millis(500)).await; } // le message attend le retour au bureau
            app.tell(strings::CAPTURE_FAILED_TITLE, capture::FAILED);
        });
    }
    /// La lecture des captures en arrière-plan attend la fin d'une vidéo, d'un choix ou d'un défilement.
    pub fn follow_busy(&self, more: bool) { BUSY.store(more || film::is_filming() || self.selector.is_open() || self.scroll.borrow().is_some(), Relaxed); }

    async fn film(self: &Rc<Self>, target: RecordTarget) {
        if film::is_filming() { return; }
        if let Some(why) = desk::missing() { self.tell(strings::VIDEO_FAILED_TITLE, &why); self.show_hidden(true); return; }
        let pointer = self.settings.borrow().show_pointer;
        if !self.agree(target, pointer, strings::VIDEO_FAILED_TITLE).await { return; }
        let frame = (target.window == 0).then(|| Frame::show(target.zone)); // une fenêtre filmée est encadrée par Windows, qui la suit
        let camera = film::Camera::open(target); // dès le compte à rebours : elle met une ou deux secondes à s'allumer
        self.film_next.set(true);
        let go = self.wait(CaptureRequest::default(), FILM_DELAY).await;
        self.film_next.set(false);
        if !go { desk::forget(); return; }
        self.follow_busy(true);
        let made = film::run(target, frame, camera).await;
        self.follow_film();
        self.follow_busy(false);
        history::read();
        self.show_hidden(made.is_none());
        if let Some(path) = made { video::open(&path); }
    }

    /// Sous Wayland, le bureau demande à l'utilisateur ce qu'il veut montrer. Faux s'il refuse.
    async fn agree(&self, target: RecordTarget, pointer: bool, failed: &str) -> bool {
        let given = desk::agree(target, pointer).await;
        if let Err(e) = &given { log::error("Accord du bureau", e); self.tell(failed, strings::CAPTURE_REFUSED); }
        let given = given.unwrap_or(false);
        if !given { self.show_hidden(true); }
        given
    }

    /// Enregistre un guide : une capture à chaque clic, jusqu'à ce que l'utilisateur termine (CAP-20). `last` : dernière étape d'un guide à continuer.
    pub fn record_steps(self: &Rc<Self>, from: isize, last: Option<GuideStep>) {
        if self.hidden.borrow().is_some() || self.countdown.borrow().is_some() || self.end_steps.borrow().is_some() || self.selector.is_open() { return; }
        let app = self.clone();
        ui::spawn(async move { app.steps(from, last).await; });
    }

    async fn steps(self: &Rc<Self>, from: isize, last: Option<GuideStep>) {
        enum Said { Shot(Box<StepShot>), Undo, Done }
        let guide = last.unwrap_or_else(|| GuideStep { id: Guid::new(), title: strings::format(strings::GUIDE_NAME, &[&recent::short_date(Moment::now())]), number: 0, text: String::new() });
        let (say, heard) = std::sync::mpsc::channel::<Said>();
        let (undo, done) = (say.clone(), say.clone());
        self.hide_all(from, true);
        let bar = Rc::new(Steps::show(move || { let _ = undo.send(Said::Undo); }, { let done = done.clone(); move || { let _ = done.send(Said::Done); } }));
        if !bar.ready().await { // refusée par Windows : elle serait dans les images
            bar.hide();
            self.show_hidden(true);
            self.tell(strings::CAPTURE_FAILED_TITLE, capture::FAILED);
            return;
        }
        self.end_steps.replace(Some(Rc::new(move || { let _ = done.send(Said::Done); })));
        let ending = Arc::new(AtomicBool::new(false));
        let (over, capturer, shots) = (ending.clone(), self.selector.capturer(), say);
        capturer.keep_all(true);
        // Les boutons sont relevés sur leur propre fil, sans hook ; le clavier ne l'est jamais.
        let watcher = std::thread::spawn(move || {
            let (mut steps, start) = (StepRecorder::new(), Instant::now());
            while !over.load(Relaxed) {
                let now = screens::buttons();
                let shot = steps.look(start.elapsed(), now.at, now.buttons, now.swapped, snapshot::shown_at, |p| elements::name_at(p.0, p.1), |zone| capturer.zone(zone).unwrap_or_else(|e| { log::error("Étape", &e); Bitmap::from_pixels(&[0], 1) }));
                if let Some(s) = shot.filter(|s| s.image.width() > 1) { let _ = shots.send(Said::Shot(Box::new(s))); }
                std::thread::sleep(step_recorder::POLL);
            }
        });
        let (mut paths, mut number) = (Vec::<PathBuf>::new(), guide.number);
        let heard = Arc::new(std::sync::Mutex::new(heard));
        loop {
            let from = heard.clone();
            // Une étape après l'autre, sans retarder le clic suivant.
            let Some(said) = ui::job(move || from.lock().ok().and_then(|h| h.recv().ok())).await else { break };
            match said {
                Said::Done => break,
                Said::Undo => if let Some(path) = paths.pop() { self.recycle(&path); number -= 1; },
                Said::Shot(_) if number >= GuideStep::MAX_STEPS => break,
                Said::Shot(shot) => {
                    let (library, step) = (self.paths.library.clone(), GuideStep { number: number + 1, ..guide.clone() });
                    let written = ui::job(move || { let now = Moment::now(); let path = recent::new_path(&library, now); std::fs::create_dir_all(&library)?; project::write(&path, &guides::document(&shot, now, step), &shot.image, &shot.image.to_png())?; crow_core::Result::Ok(path) }).await;
                    match written { Ok(path) => { paths.push(path); number += 1; } Err(e) => { log::error("Étape non enregistrée", &e); self.tell(strings::GUIDE, strings::PIN_SAVE_FAILED); break; } }
                }
            }
            bar.count((number - guide.number) as usize);
        }
        ending.store(true, Relaxed);
        let _ = ui::job(move || watcher.join().is_ok()).await;
        self.selector.capturer().keep_all(false);
        bar.hide();
        self.end_steps.take();
        log::info_numbers("Guide, étapes", &[paths.len() as i64]);
        self.show_hidden(paths.is_empty());
        if !paths.is_empty() { guide::open(guide.id); }
    }

    /// Assemble une page qui défile, puis l'ouvre dans l'éditeur (CAP-12).
    async fn scroll(self: &Rc<Self>, shot: Shot) {
        let zone = shot.zone;
        if is_wayland() && !bars::has_room(zone) { self.tell(strings::MODE_SCROLL, strings::DESK_SCROLL_ROOM); self.show_hidden(true); return; } // avant que le bureau demande l'accord
        let _frame = Frame::show(zone);
        let by_hand = if is_wayland() { // il ne laisse pas tourner la molette d'une autre application : rien à demander
            if !self.agree(RecordTarget { zone, window: 0 }, false, strings::CAPTURE_FAILED_TITLE).await { return; }
            true
        } else {
            let before = self.settings.borrow().scroll_by_hand;
            let (asking, answer) = Asking::show(before);
            self.scroll_choice.replace(Some(asking));
            let answer = answer.await;
            self.scroll_choice.take();
            let Some(by_hand) = answer else { self.show_hidden(true); return };
            if by_hand != before { self.change(|s| s.scroll_by_hand = by_hand); }
            by_hand
        };
        ui::sleep(Duration::from_millis(250)).await; // la question quitte l'écran
        let at = (shot.at.0, zone.y + zone.height / 3); // assez haut pour qu'un survol ne marque que ce qui est déjà pris
        foreground::set_mouse(at.0, at.1);
        let wheel = move |notches: i32| {
            let mouse = screens::mouse();
            if (mouse.0 - at.0).abs() + (mouse.1 - at.1).abs() > 60 { return false; } // la main tremble ; au-delà, elle reprend la souris
            foreground::set_mouse(at.0, at.1);
            foreground::wheel(notches);
            true
        };
        let capturer = self.selector.capturer();
        capturer.keep_all(true);
        let capture = ScrollCapture::new(&shot.image, move || capturer.zone(zone), wheel);
        let state = capture.state();
        state.set_auto(!by_hand);
        self.scroll.replace(Some(state.clone()));
        self.follow_busy(true);
        let dropped = Rc::new(Cell::new(false));
        let bar = Scrolling::show(state.clone(), zone, { let (d, s) = (dropped.clone(), state); move || { d.set(true); s.stop(); } });
        let result = ui::job(move || capture.run()).await;
        self.selector.capturer().keep_all(false);
        self.scroll.take();
        self.follow_busy(false);
        bar.hide();
        if dropped.get() { self.show_hidden(true); return; }
        let (image, end) = result.unwrap_or_else(|e| { log::error("Défilement", &e); (shot.image.clone(), ScrollEnd::Lost) });
        log::info_numbers("Défilement, lignes", &[image.height() as i64]);
        self.edit(Shot { image, pointer: None, ..shot });
        match end { ScrollEnd::Lost => self.tell(strings::SCROLL_LOST_TITLE, strings::SCROLL_LOST_TEXT), ScrollEnd::Full => self.tell(strings::SCROLL_FULL_TITLE, strings::SCROLL_FULL_TEXT), _ => {} }
    }

    /// Copie le texte d'une image, lu sur ce poste (CAP-19).
    async fn read_text(self: &Rc<Self>, image: Bitmap) {
        match ui::job(move || ocr::text(&image)).await {
            None => self.tell(strings::TEXT_FAILED_TITLE, ocr::MISSING),
            Some(t) if t.is_empty() => self.tell(strings::TEXT_NONE_TITLE, strings::TEXT_NONE_TEXT),
            Some(t) => if clipboard::words(&t) { self.tell(strings::TEXT_COPIED, &strings::format(strings::TEXT_COPIED_TEXT, &[&crow_core::document::utf16_len(&t)])); } // pas le texte : Windows garde ses notifications
                else { self.tell(strings::COPY_FAILED_TITLE, strings::CLIPBOARD_BUSY_TEXT); }
        }
    }

    // --- Ce que devient une image ---

    /// Ouvre comme une capture une image venue d'ailleurs.
    pub fn new_image(&self, image: Bitmap) { self.new_project(Project { document: Document::of(&image, Moment::now(), None), png: vec![], image }); }
    pub fn new_project(&self, project: Project) { let path = recent::new_path(&self.paths.library, project.document.captured); editor::open(project, &path); }

    /// Ouvre l'image dans l'éditeur, ou l'envoie où la demande le dit.
    fn edit(self: &Rc<Self>, shot: Shot) {
        let Shot { image, pointer, issue, zone, request, .. } = shot;
        let (target, pinned) = (request.target, request.usage == CaptureUse::Pin);
        let from = self.hidden.borrow().as_ref().and_then(|h| editor::with_handle(h.from));
        let editor = from.or_else(editor::last);
        let again = self.renewed.take().filter(|e| !e.is_gone() && !pinned);
        self.show_hidden(false);
        if let Some(again) = again { again.renew(image, pointer); again.raise(); return; }
        let now = Moment::now();
        let document = Document::of(&image, now, pointer.clone());
        let flat = if pointer.is_none() { image.clone() } else { render::flatten(&document, &image) };
        if self.settings.borrow().copy_after_capture && target != CaptureTarget::File || target == CaptureTarget::Clipboard { self.copy(flat.clone()); }
        let path = recent::new_path(&self.paths.library, now);
        if pinned { self.keep(document, image, &path); pin::pin(flat, &path, Some(zone)); }
        else if target != CaptureTarget::Editor {
            self.keep(document, image.clone(), &path);
            if target == CaptureTarget::Clipboard { let p = path.clone(); self.tell_then(strings::PRESET_COPIED, &strings::format(strings::PRESET_COPIED_TEXT, &[&image.width(), &image.height()]), move || app().open_project(&p, None)); }
            else { let to = request.output.unwrap_or_else(|| self.paths.images.join(path.file_name().unwrap_or_default()).with_extension("png")); self.export(flat, to); }
        } else {
            // La même fenêtre sert aux captures qui s'enchaînent ; la précédente reste dans l'historique.
            let project = Project { document, png: vec![], image }; // encodé par la sauvegarde, hors de ce fil
            match editor { Some(e) => match e.try_replace(project, &path) { None => e.raise(), Some(project) => editor::open(project, &path) }, None => editor::open(project, &path) }
        }
        match issue {
            Some(Issue::ProtectedWindow) => { log::info("Capture incomplète : fenêtre protégée"); self.tell(strings::PROTECTED_TITLE, strings::PROTECTED_WINDOW_TEXT); }
            Some(Issue::BlackCenter) => { log::info("Capture incomplète : centre noir"); self.tell(strings::BLACK_CENTER_TITLE, strings::BLACK_CENTER_TEXT); }
            None => {}
        }
    }

    pub fn copy(self: &Rc<Self>, image: Bitmap) {
        let app = self.clone();
        ui::spawn(async move { if !copy_image(image).await { app.tell(strings::COPY_FAILED_TITLE, strings::CLIPBOARD_BUSY_TEXT); } });
    }

    fn export(self: &Rc<Self>, flat: Bitmap, path: PathBuf) {
        let (app, quality, to) = (self.clone(), self.settings.borrow().jpeg_quality as u32, path.clone());
        ui::spawn(async move {
            let done = ui::job(move || { if let Some(folder) = to.parent() { std::fs::create_dir_all(folder)?; } export::write(&to, &export::encode(&to, &flat, quality)?) }).await;
            match done { Ok(()) => app.tell_about(strings::PRESET_FILED, &name_of(&path), &path), Err(e) => { log::error("Image enregistrée", &e); app.tell(strings::PRESET_FILE_FAILED, strings::PRESET_FILE_FAILED_TEXT); } }
        });
    }

    /// Glisse l'image finale vers une autre application. Un dossier par geste : le fichier précédent peut être en cours de lecture.
    pub async fn drag(&self, window: isize, image: Bitmap, captured: Moment) {
        let (folder, name) = (self.paths.temp.join(Guid::new().to_string()), format!("{}.png", export::file_name(captured)));
        let file = folder.join(name);
        let to = file.clone();
        if let Err(e) = ui::job(move || { std::fs::create_dir_all(to.parent().unwrap_or(&to))?; std::fs::write(&to, image.to_png()) }).await { log::error("Glisser", &e); return; }
        if !drag::file(window, &file) { let _ = std::fs::remove_dir_all(folder); }
    }

    /// Une épingle n'a pas d'éditeur pour enregistrer sa capture.
    fn keep(self: &Rc<Self>, document: Document, image: Bitmap, path: &Path) {
        let (app, path) = (self.clone(), path.to_owned());
        ui::spawn(async move {
            let done = ui::job(move || { if let Some(folder) = path.parent() { std::fs::create_dir_all(folder)?; } project::write(&path, &document, &image, &image.to_png()) }).await;
            if let Err(e) = done { log::error("Capture épinglée", &e); app.tell(strings::PIN_NAME, strings::PIN_SAVE_FAILED); } else { history::read(); }
        });
    }

    // --- Projets ---

    /// `into` : éditeur où le montrer, à la place du sien. Sinon, une nouvelle fenêtre. Une vidéo s'ouvre dans sa propre fenêtre.
    pub fn open_project(self: &Rc<Self>, path: &Path, into: Option<Rc<Editor>>) {
        if recent::is_video(path) { video::open(path); return; }
        let path = path.to_owned();
        ui::spawn(async move {
            if let Some(open) = editor::of(&path) { open.raise(); return; }
            let from = path.clone();
            let read = ui::job(move || project::read(&from)).await;
            if let Some(open) = editor::of(&path) { open.raise(); return; } // demandé deux fois
            match read {
                Ok(project) => match &into { Some(e) => e.replace(project, &path), None => editor::open(project, &path) },
                Err(e) => { log::error("Projet non ouvert", &e); ui::tell(0, strings::OPEN_FAILED_TITLE, &format!("{}\n\n{}", why_unreadable(&e), name_of(&path))).await; }
            }
            if let Some(into) = into.filter(|e| e.is_gone()) { into.close(); } // rien n'a remplacé la capture supprimée
        });
    }

    fn recover(self: &Rc<Self>, lost: Vec<PathBuf>) {
        log::info_numbers("Arrêt brutal, captures ouvertes", &[lost.len() as i64]);
        let app = self.clone();
        ui::spawn(async move {
            let question = if lost.len() == 1 { strings::RECOVER_ONE.to_owned() } else { strings::format(strings::RECOVER_MANY, &[&lost.len()]) };
            if ui::ask(ui::first().await, strings::APP_NAME, &question, true).await { for path in &lost { app.open_project(path, None); } }
        });
    }

    /// Met un projet ou une vidéo à la Corbeille. Ouvert, un projet laisse sa place au suivant ; la fenêtre d'une vidéo se ferme. Faux s'il est toujours là.
    pub fn recycle(self: &Rc<Self>, path: &Path) -> bool {
        if recent::is_video(path) && !(video::let_go(path) && shell::is_free(path)) { return false; } // l'export la lit encore
        let open = editor::of(path);
        if let Some(e) = &open { e.rescue(); } // attend une écriture en cours, qui recréerait le fichier
        if !shell::recycle(path) { return false; }
        self.read_captures(); // son texte sort de l'index
        if let Some(e) = open { e.vanish(); }
        true
    }

    /// Faux si cette capture est ouverte et que ses dernières annotations, masques compris, n'ont pas pu être enregistrées : rien ne doit sortir de son fichier.
    pub fn up_to_date(&self, path: &Path) -> bool { editor::of(path).is_none_or(|e| e.rescue()) }

    /// Document d'une capture, tel qu'il est dans l'éditeur s'il y est ouvert.
    pub async fn document(&self, path: &Path) -> crow_core::Result<Document> { if let Some(e) = editor::of(path) { return Ok(e.document()); } let path = path.to_owned(); ui::job(move || project::document(&path)).await }

    /// Change ce qui accompagne une capture, ouverte ou non.
    pub async fn note(&self, path: &Path, change: impl FnOnce(Document) -> Document + Send + 'static) -> crow_core::Result<()> {
        if let Some(e) = editor::of(path) { e.note(change); return Ok(()); }
        let path = path.to_owned();
        ui::job(move || note_file(&path, change)).await
    }

    /// Lit en arrière-plan les captures nouvelles ou modifiées.
    pub fn read_captures(&self) {
        let open: Vec<PathBuf> = editor::all().iter().filter(|e| !e.is_gone()).map(|e| e.path()).collect();
        let (index, with_text) = (self.index.clone(), self.settings.borrow().read_captures);
        std::thread::spawn(move || index.refresh(with_text, &open, &|| BUSY.load(Relaxed), &ocr::text, &|| ui::post(history::index_changed)));
    }

    // --- Fenêtres ---

    /// `history` : afficher l'historique, même s'il y était masqué.
    pub fn show_main(&self, history: bool) { self.come_back(); home::show(history); }
    pub fn show_settings(&self, hotkeys: bool) { self.come_back(); settings::show(hotkeys); }
    fn come_back(&self) { // elles sont peut-être retirées de l'écran
        if let Some(c) = self.countdown.borrow().clone() { c.end(false); }
        self.show_hidden(false);
    }

    /// Quitte CROW, sauf si l'utilisateur garde une capture qui n'a pas pu être enregistrée : un arrêt déjà commencé ne lui laisserait plus ce choix.
    pub fn quit(self: &Rc<Self>) { self.quit_then(|| {}); }
    /// `then` : à faire juste avant l'arrêt, si rien ne le retient.
    pub fn quit_then(self: &Rc<Self>, then: impl FnOnce() + 'static) {
        if self.quitting.replace(true) { return; }
        let app = self.clone();
        ui::spawn(async move {
            guide::keep_all().await;
            for e in editor::all() { if !e.try_close().await { app.quitting.set(false); return; } }
            then();
            let _ = slint::quit_event_loop();
        });
    }
}

/// Faux si une autre application occupe le presse-papiers.
/// Comme `App::note`, pour une capture qui n'est pas ouverte. Bloque.
pub fn note_file(path: &Path, change: impl FnOnce(Document) -> Document) -> crow_core::Result<()> {
    let project = project::read(path)?;
    let next = change(project.document.clone());
    if next != project.document { project::write(path, &next, &project.image, &project.png)?; }
    Ok(())
}

/// Image d'un fichier. Bloque, comme la suivante.
pub fn open_picture(path: &Path, side: i32) -> crow_core::Result<Bitmap> {
    #[cfg(windows)]
    if crate::windows::tiff::is(path) { return crate::windows::tiff::open(path, side); }
    picture_import::open(path, side)
}
/// Image du presse-papiers, ou du premier fichier image qui y est copié. `Fault::Io` : il est occupé, ou ce fichier est ailleurs.
pub fn pasted(side: i32) -> crow_core::Result<Option<Bitmap>> {
    let busy = |e| { log::error("Presse-papiers", &e); Fault::Io(std::io::ErrorKind::WouldBlock.into()) };
    if let Some(image) = clipboard::read_image().map_err(busy)? { return Ok(Some(picture_import::fitted(&image, side))); }
    clipboard::read_files().map_err(busy)?.iter().find(|p| picture_import::is_picture(p)).map(|p| open_picture(p, side)).transpose()
}
pub fn why_not_added(e: &Fault) -> &'static str { if matches!(e, Fault::Io(e) if e.kind() == std::io::ErrorKind::WouldBlock) { strings::CLIPBOARD_BUSY_TEXT } else { strings::PICTURE_FAILED } }

pub async fn copy_image(image: Bitmap) -> bool { ui::job(move || clipboard::image(&image.to_png(), &clipboard::dib(&image))).await }

pub fn name_of(path: &Path) -> String { path.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default() }
