//! Fenêtre des réglages et accueil du premier lancement. Un choix s'applique et s'enregistre aussitôt.
use crate::{app::app, film, names::TEST, ui::{self, Desk, HotkeyRow, PresetRow, SettingsWindow, Shown}, update, video, windows::{hotkeys, hwnd_of, is_wayland, ocr, screens, shell, surface, tray}};
use crow_media::system::webcam;
use crow_core::{hotkey::{Hotkey, HotkeyAction, HotkeyResult, Key, Modifiers}, log, selection::{CaptureKind, CaptureTarget, CaptureUse}, settings::{AppTheme, Preset, Settings, VideoQuality, WebcamCorner, WebcamLook, WebcamSize, ZoneShape}, strings, updates::{self, UpdateError}};
use slint::{ComponentHandle, Model, ModelRc, SharedString, VecModel, winit_030::{EventResult, WinitWindowAccessor, winit::{event::{ElementState, KeyEvent, WindowEvent}, keyboard::{KeyLocation, ModifiersState}, platform::{modifier_supplement::KeyEventExtModifierSupplement, scancode::PhysicalKeyExtScancode}}}};
use std::{cell::{Cell, RefCell}, rc::Rc, sync::{Arc, atomic::{AtomicBool, Ordering::Relaxed}}};
use HotkeyAction::*;

const ACTIONS: [HotkeyAction; 11] = [Capture, LastRegion, Record, Draw, Pins, Pause, Preset1, Preset2, Preset3, Preset4, Preset5];
const FPS: [i32; 2] = [30, 60];
const LONGEST_NAME: usize = 40;

/// Raccourci tel qu'il est écrit sur le clavier de l'utilisateur.
pub fn label(h: Hotkey) -> String { h.label(|key| shell::key_name(key.code().into())) }

fn name_of(action: HotkeyAction) -> String {
    match action {
        Capture => strings::ACTION_CAPTURE, LastRegion => strings::ACTION_LAST_REGION, Record => strings::ACTION_RECORD, Draw => strings::ACTION_DRAW, Pins => strings::ACTION_PINS, Pause => strings::ACTION_PAUSE,
        _ => return action.preset().and_then(|i| app().settings.borrow().presets.get(i).map(|p| p.name.clone())).unwrap_or_else(|| strings::SETTINGS_PRESETS.into()),
    }.into()
}

/// Commande à confier au bureau pour cette action.
fn command(action: HotkeyAction, name: &str) -> String {
    let order = match action { Capture => "--capture zone".into(), LastRegion => "--capture last".into(), Record => "--record".into(), Draw => "--draw".into(), Pins => "--pins".into(), Pause => "--pause".into(), _ => format!("--preset \"{name}\"") };
    format!("\"{}\" {order}", shell::program().display())
}

fn list(all: impl IntoIterator<Item = impl Into<SharedString>>) -> ModelRc<SharedString> { Rc::new(VecModel::from_iter(all.into_iter().map(Into::into))).into() }

/// Au milieu de son écran. Retirée de la vue d'ici là : elle ne doit pas se déplacer sous les yeux.
pub fn open<T: ComponentHandle + 'static>(ui: &T) {
    ui::open(ui);
    if let Some(h) = ui::handle_of(ui.window()) { surface::cloak(h, true); }
    let weak = ui.as_weak();
    ui::spawn(async move {
        let Some(ui) = weak.upgrade() else { return };
        let Ok(window) = ui.window().winit_window().await else { return };
        let h = hwnd_of(&window);
        if let Some(d) = screens::of(h) { surface::center(h, screens::work_area(&d).unwrap_or(d.bounds)); }
        surface::cloak(h, false);
    });
}

// --- Réglages ---

thread_local!(static OPENED: RefCell<Option<Rc<Window>>> = const { RefCell::new(None) });

struct Window {
    ui: SettingsWindow,
    startup: shell::Startup,
    recording: Cell<Option<HotkeyAction>>,
    held: Cell<ModifiersState>,
    renaming: RefCell<Option<(usize, String)>>, // nom tapé, pas encore enregistré
    shapes: RefCell<Vec<Vec<Option<ZoneShape>>>>, // proportions proposées par chaque préréglage
    jpegs: Vec<i32>,
    cameras: RefCell<Vec<String>>, // identifiants ; vide tant que la liste n'est pas lue
    download: RefCell<Option<Arc<AtomicBool>>>,
}

/// `hotkeys` : sur la page des raccourcis.
pub fn show(hotkeys: bool) {
    let known = OPENED.with_borrow(Clone::clone);
    let window = known.clone().unwrap_or_else(Window::new);
    if hotkeys { window.ui.set_tab(2); }
    if known.is_some() { ui::raise(window.ui.window()); } else { OPENED.set(Some(window.clone())); open(&window.ui); window.ui.invoke_take_keys(); }
}

impl Window {
    fn new() -> Rc<Window> {
        let ui = ui::make(ui::Style::default(), SettingsWindow::new);
        ui::dress(&ui);
        let quality = app().settings.borrow().jpeg_quality;
        let mut jpegs = vec![60, 70, 80, 90, 95, 100, quality];
        jpegs.sort_unstable();
        jpegs.dedup();
        ui.set_version(strings::format(strings::SETTINGS_VERSION, &[&updates::CURRENT]).into());
        ui.set_videos(strings::format(strings::SETTINGS_VIDEO_FOLDER, &[&app().paths.videos.display()]).into());
        ui.set_updates_on(update::allowed());
        let desk = ui.global::<Desk>();
        desk.set_linux(cfg!(not(windows)));
        desk.set_wayland(is_wayland());
        ui.set_jpegs(list(jpegs.iter().map(|q| format!("{q} %"))));
        let w = Rc::new(Window { ui, startup: shell::Startup::new(), recording: Cell::new(None), held: Cell::default(), renaming: RefCell::default(), shapes: RefCell::default(), jpegs, cameras: RefCell::default(), download: RefCell::default() });
        w.show();
        w.show_presets();
        w.show_update(updates::waiting(&app().settings.borrow()), strings::UPDATE_HINT);
        w.listen();
        let weak = Rc::downgrade(&w);
        ui::spawn(async move { // seuls les noms sont lus : aucune webcam ne s'allume
            let all = ui::job(cameras).await;
            let Some(w) = weak.upgrade() else { return };
            w.ui.set_cameras(list(all.iter().map(|c| c.1.as_str())));
            w.cameras.replace(all.into_iter().map(|c| c.0).collect());
            w.show();
            let (bar, reader) = ui::job(|| (tray::is_there(), ocr::is_there())).await;
            w.ui.global::<Desk>().set_no_tray(!bar);
            w.ui.global::<Desk>().set_no_reader(!reader);
        });
        w
    }

    fn listen(self: &Rc<Self>) {
        // Chaque fonction ne garde qu'un lien faible : la fenêtre fermée est libérée.
        fn on(w: &Rc<Window>, act: fn(&Rc<Window>)) -> impl Fn() + 'static { let w = Rc::downgrade(w); move || if let Some(w) = w.upgrade() { act(&w); } }
        fn at(w: &Rc<Window>, act: fn(&Rc<Window>, usize)) -> impl Fn(i32) + 'static { let w = Rc::downgrade(w); move |i| if let Some(w) = w.upgrade() { act(&w, i as usize); } }
        let ui = &self.ui;
        ui.on_changed(on(self, |w| w.keep()));
        ui.on_closed(on(self, |w| { let _ = w.ui.hide(); w.close(); }));
        ui.on_write_to_us(|| if !shell::write_to("crow@gulolab.fr") { log::info("Messagerie introuvable"); }); // l'adresse reste lisible
        ui.on_open_logs(on(self, |w| if !shell::open_folder(&app().paths.logs) { w.tell(strings::OPEN_UNREACHABLE); }));
        ui.on_record(at(self, |w, i| w.record(ACTIONS[i])));
        ui.on_left(at(self, |w, i| if w.recording.get() == Some(ACTIONS[i]) { w.stop(); }));
        ui.on_clear(at(self, |w, i| w.choose(ACTIONS[i], None)));
        ui.on_add(on(self, |w| {
            w.keep_name();
            app().change(|s| if s.presets.len() < Preset::MAX { s.presets.push(Preset { name: strings::format(strings::PRESET_NAME, &[&(s.presets.len() + 1)]), ..Default::default() }) });
            w.show_presets();
        }));
        ui.on_remove(at(self, |w, i| { w.keep_name(); app().remove_preset(i); w.show_presets(); }));
        ui.on_preset_changed(at(self, |w, i| w.keep_preset(i)));
        let w = Rc::downgrade(self);
        ui.on_renaming(move |i, text| {
            let short: String = text.chars().scan(0, |n, c| { *n += c.len_utf16(); (*n <= LONGEST_NAME).then_some(c) }).collect();
            if let Some(w) = w.upgrade() { w.renaming.replace(Some((i as usize, short.clone()))); }
            short.into()
        });
        ui.on_renamed(on(self, |w| w.keep_name()));
        ui.on_look(on(self, |w| w.look()));
        ui.on_install(on(self, |w| w.install()));
        ui.on_cancel(on(self, |w| w.cancel()));
        ui.on_show_page(|| if !shell::open_page(&updates::page_of(updates::waiting(&app().settings.borrow()))) { log::info("Navigateur introuvable"); });
        let w = Rc::downgrade(self);
        ui.window().on_winit_window_event(move |_, event| {
            let Some(w) = w.upgrade() else { return EventResult::Propagate };
            match event {
                WindowEvent::Focused(true) => w.show(), // ils ont pu changer ailleurs
                WindowEvent::Focused(false) => { w.stop(); w.keep_name(); }
                WindowEvent::ModifiersChanged(m) => w.held.set(m.state()),
                WindowEvent::KeyboardInput { event, .. } if event.state == ElementState::Pressed && w.press(event) => return EventResult::PreventDefault,
                _ => {}
            }
            EventResult::Propagate
        });
        let w = Rc::downgrade(self);
        ui.window().on_close_requested(move || { if let Some(w) = w.upgrade() { w.close(); } slint::CloseRequestResponse::HideWindow });
    }

    /// Échap ou la croix ne retirent pas le clavier du champ : le nom tapé est gardé ici.
    fn close(&self) {
        self.stop();
        self.keep_name();
        if let Some(d) = &*self.download.borrow() { d.store(true, Relaxed); } // l'installeur lancé, il n'y a plus rien à annuler
        ui::later(|| { OPENED.take(); });
    }

    fn tell(&self, text: &'static str) { let owner = ui::handle_of(self.ui.window()).unwrap_or(0); ui::spawn(async move { ui::tell(owner, strings::SETTINGS_TITLE, text).await; }); }

    fn show(&self) {
        let s = app().settings.borrow().clone();
        let at = |found: Option<usize>| found.map_or(-1, |i| i as i32);
        self.ui.set_v(Shown {
            theme: s.theme as i32, startup: self.startup.enabled(), copy: s.copy_after_capture, pointer: s.show_pointer, read: s.read_captures, updates: s.check_updates, jpeg: at(self.jpegs.iter().position(|q| *q == s.jpeg_quality)),
            fps: at(FPS.iter().position(|f| *f == s.video_fps)), quality: s.video_quality as i32, sound: s.record_sound, microphone: s.record_microphone,
            webcam: s.show_webcam, camera: self.camera_of(&s), corner: s.webcam.corner as i32, size: s.webcam.size as i32, shape: i32::from(!s.webcam.round),
            clicks: s.show_clicks, keys: s.show_keys,
        });
        self.ui.set_relay(hotkeys::relay_runs());
        self.show_hotkeys();
    }

    /// Un choix vient de changer dans la fenêtre.
    fn keep(&self) {
        let (v, before) = (self.ui.get_v(), app().settings.borrow().clone());
        let look = WebcamLook { corner: WebcamCorner::ALL[v.corner as usize], size: WebcamSize::ALL[v.size as usize], round: v.shape == 0 };
        let filmed = (v.webcam, v.camera, look) != (before.show_webcam, self.camera_of(&before), before.webcam);
        let now = Settings {
            theme: AppTheme::ALL[v.theme as usize], copy_after_capture: v.copy, show_pointer: v.pointer, read_captures: v.read, check_updates: v.updates,
            jpeg_quality: self.jpegs.get(v.jpeg as usize).copied().unwrap_or(before.jpeg_quality), video_fps: FPS.get(v.fps as usize).copied().unwrap_or(before.video_fps), video_quality: VideoQuality::ALL[v.quality as usize],
            record_sound: v.sound, record_microphone: v.microphone, show_clicks: v.clicks, show_keys: v.keys,
            show_webcam: v.webcam, webcam: look, webcam_id: self.cameras.borrow().get(v.camera as usize).filter(|_| filmed).or(before.webcam_id.as_ref()).cloned(),
            ..before.clone()
        };
        if v.startup != self.startup.enabled() && let Err(e) = self.startup.enable(v.startup) { log::error("Lancement au démarrage", &e); self.show(); self.tell(if cfg!(windows) { strings::STARTUP_ERROR } else { strings::DESK_STARTUP_ERROR }); }
        if now == before { return; }
        let (theme, read) = (now.theme, now.read_captures);
        let saved = app().update(now);
        if theme != before.theme { ui::apply(theme); if !saved { self.tell(strings::SETTINGS_SAVE_ERROR); } }
        if read != before.read_captures { app().read_captures(); }
    }
    fn camera_of(&self, s: &Settings) -> i32 { self.cameras.borrow().iter().position(|c| Some(c) == s.webcam_id.as_ref()).unwrap_or(0) as i32 }

    // --- Raccourcis ---

    fn show_hotkeys(&self) {
        self.ui.set_hotkeys(Rc::new(VecModel::from_iter(ACTIONS.map(|a| { let name = name_of(a); HotkeyRow { command: command(a, &name).into(), clear: strings::format(strings::HOTKEY_CLEAR_FOR, &[&name]).into(), name: name.into(), text: app().hotkeys().of(a).map_or(strings::HOTKEY_NONE.into(), label).into() } }))).into());
    }

    fn record(self: &Rc<Self>, action: HotkeyAction) {
        self.stop();
        self.recording.set(Some(action));
        self.ui.set_message(SharedString::new());
        self.ui.set_recording(action as i32);
        let w = Rc::downgrade(self);
        app().hotkeys().record(Some(Rc::new(move |h| if let Some(w) = w.upgrade() { w.choose(action, Some(h)); }))); // Impr. écran et les raccourcis déjà actifs n'arrivent pas jusqu'à la fenêtre
    }
    fn stop(&self) { if self.recording.take().is_some() { app().hotkeys().record(None); self.ui.set_recording(-1); } }

    /// Vrai si la touche a servi à la saisie d'un raccourci.
    fn press(&self, e: &KeyEvent) -> bool {
        let Some(action) = self.recording.get() else { return false };
        let held = self.held.get();
        let modifiers = [(held.alt_key(), Modifiers::ALT), (held.control_key(), Modifiers::CONTROL), (held.shift_key(), Modifiers::SHIFT), (held.super_key(), Modifiers::WINDOWS)].into_iter().filter(|m| m.0).fold(Modifiers::NONE, |all, m| all | m.1);
        let Some(key) = Key::from_code(code_of(e)) else { return true };
        if key == Key::TAB && !modifiers.intersects(Modifiers::ALT | Modifiers::CONTROL | Modifiers::WINDOWS) { return false; } // changer de champ annule la saisie
        if e.repeat || (0xA0..=0xA5).contains(&key.code()) || matches!(key.code(), 0x10..=0x12 | 0x5B | 0x5C) { return true; } // Maj, Ctrl, Alt et Windows seuls
        if key == Key::ESCAPE && modifiers == Modifiers::NONE { self.stop(); } else { self.choose(action, Some(Hotkey::new(modifiers, key))); }
        true
    }

    fn choose(&self, action: HotkeyAction, hotkey: Option<Hotkey>) {
        let result = app().hotkeys().set(action, hotkey);
        let name = hotkey.map(label).unwrap_or_default();
        let message = match result {
            HotkeyResult::Ok => { let now = app().settings.borrow().with_hotkey(action, hotkey); if app().update(now) { String::new() } else { strings::SETTINGS_SAVE_ERROR.into() } }
            HotkeyResult::Unusable => strings::format(strings::HOTKEY_UNUSABLE, &[&name]),
            HotkeyResult::ReservedByWindows => strings::format(strings::HOTKEY_RESERVED, &[&name]),
            HotkeyResult::UsedByCrow => strings::format(strings::HOTKEY_USED_BY_CROW, &[&name, &hotkey.and_then(|h| app().hotkeys().owner(h)).map(name_of).unwrap_or_default()]),
            HotkeyResult::UsedElsewhere => strings::format(strings::HOTKEY_USED_ELSEWHERE, &[&name]),
        };
        self.ui.set_message(message.into());
        self.stop();
        self.show_hotkeys();
    }

    // --- Préréglages ---

    fn show_presets(&self) {
        self.stop();
        let presets = app().settings.borrow().presets.clone();
        let shapes: Vec<Vec<Option<ZoneShape>>> = presets.iter().map(|p| {
            let known = std::iter::once(None).chain(ZoneShape::CHOICES.iter().copied().map(Some));
            let own = p.shape.filter(|s| !ZoneShape::CHOICES.contains(s)); // saisie dans le fichier de réglages
            known.chain(own.map(Some)).collect()
        }).collect();
        let rows = presets.iter().zip(&shapes).map(|(p, all)| PresetRow {
            name: p.name.as_str().into(), kind: p.kind as i32, usage: p.usage as i32, shape: all.iter().position(|s| *s == p.shape).unwrap_or(0) as i32, target: p.target as i32, pointer: p.pointer,
            shapes: list(all.iter().map(|s| s.map_or(strings::SHAPE_FREE.into(), |s| s.display()))),
        });
        self.ui.set_presets(Rc::new(VecModel::from_iter(rows)).into());
        self.ui.set_can_add(presets.len() < Preset::MAX);
        self.shapes.replace(shapes);
        self.show_hotkeys();
    }

    fn keep_preset(&self, i: usize) {
        let Some(row) = self.ui.get_presets().row_data(i) else { return };
        let shape = self.shapes.borrow()[i][row.shape as usize];
        app().change(|s| if let Some(p) = s.presets.get_mut(i) { *p = Preset { kind: CaptureKind::ALL[row.kind as usize], usage: CaptureUse::ALL[row.usage as usize], target: CaptureTarget::ALL[row.target as usize], shape, pointer: row.pointer, ..p.clone() }; });
    }

    /// Enregistre le nom en cours de frappe : une écriture par nom, et non par lettre.
    fn keep_name(&self) {
        let Some((i, name)) = self.renaming.take() else { return };
        let name = name.trim();
        if name.is_empty() || app().settings.borrow().presets.get(i).is_none_or(|p| p.name == name) { return; }
        app().change(|s| s.presets[i].name = name.into());
        self.show_hotkeys();
    }

    // --- Nouvelle version ---

    /// `otherwise` : texte quand il n'y a rien à installer.
    fn show_update(&self, version: Option<&str>, otherwise: &str) {
        let mut text = version.map_or(otherwise.into(), |v| strings::format(strings::UPDATE_FOUND, &[&v]));
        if cfg!(not(windows)) && version.is_some() && !update::is_installed() { text = format!("{text}\n{}", strings::DESK_UPDATE_PACKAGE); }
        self.ui.set_update_text(text.into());
        self.ui.set_can_install(version.is_some() && update::is_installed());
        self.ui.set_has_page(version.is_some());
    }
    fn failed(&self, e: &UpdateError) {
        log::error("Mise à jour", e);
        self.ui.set_update_text(e.to_string().into());
        self.ui.set_has_page(true);
    }

    fn look(self: &Rc<Self>) {
        let weak = Rc::downgrade(self);
        self.ui.set_can_look(false);
        ui::spawn(async move {
            let found = ui::job(|| updates::newer(updates::CURRENT, update::get)).await;
            if let Ok(version) = &found && *version != app().settings.borrow().update_found { app().change(|s| s.update_found = version.clone()); }
            let Some(w) = weak.upgrade() else { return };
            match found { Ok(version) => w.show_update(version.as_deref(), strings::UPDATE_NONE), Err(e) => w.failed(&e) }
            w.ui.set_can_look(true);
        });
    }

    fn install(self: &Rc<Self>) {
        let Some(version) = updates::waiting(&app().settings.borrow()).map(str::to_owned) else { return };
        if is_writing_video() { self.ui.set_update_text(strings::UPDATE_FILMING.into()); return; }
        let stop = Arc::new(AtomicBool::new(false));
        self.download.replace(Some(stop.clone()));
        self.ui.set_update_text(strings::format(strings::UPDATE_DOWNLOADING, &[&version]).into());
        self.ui.set_progress(0.0);
        self.ui.set_downloading(true);
        let (weak, folder, stopped) = (Rc::downgrade(self), app().paths.temp.join("update"), stop.clone());
        ui::spawn(async move {
            let cancelled = stop.clone(); // « Annuler » a pu être cliqué après les derniers octets
            let ready = || with(move |w| {
                if cancelled.load(Relaxed) { return Err(UpdateError::Cancelled); }
                if is_writing_video() { return Err(UpdateError::Message(strings::UPDATE_FILMING.into())); }
                w.ui.set_installing(true);
                w.ui.set_downloading(false);
                w.ui.set_update_text(if cfg!(windows) { strings::UPDATE_INSTALLING } else { strings::DESK_UPDATE_INSTALLING }.into());
                Ok(())
            }).unwrap_or(Err(UpdateError::Cancelled));
            let e = ui::job(move || update::install(&version, &folder, &stop, |p| { with(move |w| w.ui.set_progress(p as f32)); }, ready)).await;
            if let Some(w) = weak.upgrade().filter(|_| !stopped.load(Relaxed)) { w.failed(&e); w.idle(); }
        });
    }
    /// Annuler répond aussitôt : le téléchargement, lui, ne s'arrête qu'aux prochains octets reçus.
    fn cancel(&self) {
        if let Some(d) = &*self.download.borrow() { d.store(true, Relaxed); }
        self.show_update(updates::waiting(&app().settings.borrow()), "");
        self.idle();
    }
    fn idle(&self) { self.download.take(); self.ui.set_back(true); self.ui.set_downloading(false); self.ui.set_installing(false); }
}

/// Agit sur la fenêtre depuis un autre fil ; sans effet si elle est fermée.
fn with<T: Send + 'static>(act: impl FnOnce(&Window) -> T + Send + 'static) -> Option<T> { update::asked(|| OPENED.with_borrow(Clone::clone).map(|w| act(&w))).flatten() }

/// Une vidéo se filme ou s'exporte : remplacer CROW maintenant l'interromprait.
fn is_writing_video() -> bool { film::is_filming() || video::is_exporting() }

/// Identifiant et nom de chaque webcam. N'en allume aucune.
fn cameras() -> Vec<(String, String)> { if TEST.is_some() { return ["Webcam d'essai", "Autre webcam"].map(|n| (n.to_lowercase(), n.into())).into(); } webcam::all() }

/// Code Windows d'une touche. Le pavé numérique y a les siens, que sa place seule ne donne pas.
fn code_of(e: &KeyEvent) -> u8 {
    if e.location == KeyLocation::Numpad && let Some(c) = e.key_without_modifiers().to_text().and_then(|t| t.bytes().next()) {
        if c.is_ascii_digit() { return 0x60 + c - b'0'; }
        if matches!(c, b'.' | b',') { return 0x6E; }
    }
    e.physical_key.to_scancode().map_or(0, shell::key_at)
}

pub fn look_for_update() { update::look_at_start(); }

// --- Premier lancement ---

pub use crate::first_run::{received as first_run_received, show as first_run};
