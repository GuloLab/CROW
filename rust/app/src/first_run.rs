//! Premier lancement : demande l'accord pour Impr. écran, puis fait essayer le raccourci retenu. Fermé sans choix, il revient au lancement suivant.
use crate::{app::app, settings::{self, label}, ui::{self, FirstRun}, windows::is_wayland};
use crow_core::{hotkey::{Hotkey, HotkeyAction::{self, *}, HotkeyResult, Key, Modifiers}, settings::Settings, strings};
use slint::{ComponentHandle, winit_030::{EventResult, WinitWindowAccessor, winit::event::WindowEvent}};
use std::{cell::{Cell, RefCell}, rc::Rc, time::Duration};

const PRINT_SCREEN: Hotkey = Hotkey::new(Modifiers::NONE, Key::SNAPSHOT);
const REPLACEMENT: Hotkey = Hotkey::new(Modifiers::from_bits(6), Key::F11); // Ctrl+Maj
const PATIENCE: Duration = Duration::from_secs(30);
const MINE: [HotkeyAction; 6] = [Capture, LastRegion, Record, Draw, Pins, Pause];
const WITH_PRINT_SCREEN: [(HotkeyAction, Hotkey); 6] = [(Capture, PRINT_SCREEN), (LastRegion, Hotkey::new(Modifiers::SHIFT, Key::SNAPSHOT)), (Record, Settings::DEFAULT_RECORD), (Draw, Settings::DEFAULT_DRAW), (Pins, Settings::DEFAULT_PINS), (Pause, Settings::DEFAULT_PAUSE)];

type Act = fn(&Rc<Welcome>);
struct Welcome { ui: FirstRun, primary: Cell<Act>, secondary: Cell<Act>, tried: Cell<Option<Hotkey>>, trying: Cell<bool>, timeout: slint::Timer }
thread_local!(static SHOWN: RefCell<Option<Rc<Welcome>>> = const { RefCell::new(None) });

pub fn show() {
    if cfg!(not(windows)) { if !is_wayland() { ui::spawn(ask_keys()); } return; }
    let ui = ui::make(ui::Style::default(), FirstRun::new);
    ui::dress(&ui);
    let w = Rc::new(Welcome { ui, primary: Cell::new(|_| {}), secondary: Cell::new(|_| {}), tried: Cell::new(None), trying: Cell::new(false), timeout: slint::Timer::default() });
    w.step(strings::FIRST_RUN_WELCOME, strings::FIRST_RUN_OFFER, strings::FIRST_RUN_ACCEPT, Welcome::accept, strings::FIRST_RUN_REFUSE, Welcome::refuse);
    let weak = Rc::downgrade(&w);
    w.ui.on_primary(move || if let Some(w) = weak.upgrade() { w.primary.get()(&w); });
    let weak = Rc::downgrade(&w);
    w.ui.on_secondary(move || if let Some(w) = weak.upgrade() { w.secondary.get()(&w); });
    let weak = Rc::downgrade(&w);
    w.ui.window().on_winit_window_event(move |_, event| {
        // Changé dans les réglages.
        if matches!(event, WindowEvent::Focused(true)) && let Some(w) = weak.upgrade() && w.trying.get() && app().hotkeys().of(Capture) != w.tried.get() { w.attempt(); }
        EventResult::Propagate
    });
    w.ui.window().on_close_requested(|| { ui::later(|| { SHOWN.take(); }); slint::CloseRequestResponse::HideWindow });
    settings::open(&w.ui);
    SHOWN.set(Some(w));
}

/// Le raccourci de capture est arrivé jusqu'à CROW.
pub fn received() {
    let Some(w) = SHOWN.with_borrow(Clone::clone).filter(|w| w.trying.take()) else { return };
    w.timeout.stop();
    w.step(strings::FIRST_RUN_DONE, &strings::format(strings::FIRST_RUN_DONE_TEXT, &[&w.label()]), strings::FIRST_RUN_FINISH, Welcome::close, "", Welcome::close);
}

/// Enregistre ce qui a vraiment été pris.
fn keep_taken() -> bool { let app = app(); let now = MINE.iter().fold(app.settings.borrow().clone(), |s, a| s.with_hotkey(*a, app.hotkeys().of(*a))); app.update(now) }

/// Linux : une seule question. Le bureau prête ses touches sans que ses réglages changent, et refuse aussitôt celles qu'il garde. Fermée, elle vaut non.
async fn ask_keys() {
    let (app, owner, other) = (app(), ui::first().await, label(REPLACEMENT));
    let yes = ui::ask(owner, strings::FIRST_RUN_WELCOME, &strings::format(strings::DESK_FIRST_RUN, &[&other]), true).await;
    let wanted: &[_] = if yes { &WITH_PRINT_SCREEN } else { &[(Capture, REPLACEMENT)] };
    let refused: Vec<String> = wanted.iter().filter(|(a, h)| app.hotkeys().set(*a, Some(*h)) != HotkeyResult::Ok).map(|(_, h)| label(*h)).collect();
    let instead = app.hotkeys().of(Capture).is_none() && app.hotkeys().set(Capture, Some(REPLACEMENT)) == HotkeyResult::Ok; // GNOME, par exemple, garde toujours Impr. écran
    keep_taken();
    if !refused.is_empty() { ui::tell(owner, strings::HOTKEY_START_TITLE, &strings::format(if instead { strings::DESK_KEY_INSTEAD } else { strings::HOTKEY_START_TEXT }, &[&refused.join(", "), &other])).await; }
}

fn choose_keys(_: &Rc<Welcome>) { app().show_settings(true); }

impl Welcome {
    fn label(&self) -> String { self.tried.get().map(label).unwrap_or_default() }
    fn close(self: &Rc<Self>) { let _ = self.ui.hide(); self.timeout.stop(); ui::later(|| { SHOWN.take(); }); }

    fn accept(self: &Rc<Self>) { self.choose(&WITH_PRINT_SCREEN); }
    fn refuse(self: &Rc<Self>) { self.choose(&[(Capture, REPLACEMENT)]); }

    fn choose(self: &Rc<Self>, wanted: &[(HotkeyAction, Hotkey)]) {
        let app = app();
        // Tout est rendu d'abord : après un refus, Impr. écran ne doit rester prise par aucune action.
        for a in MINE.iter().chain(&HotkeyAction::PRESETS) { app.hotkeys().set(*a, None); }
        for (a, h) in wanted { app.hotkeys().set(*a, Some(*h)); }
        if !keep_taken() { let owner = ui::handle_of(self.ui.window()).unwrap_or(0); ui::spawn(async move { ui::tell(owner, strings::FIRST_RUN_TITLE, strings::SETTINGS_SAVE_ERROR).await; }); }
        self.attempt();
    }

    fn attempt(self: &Rc<Self>) {
        self.trying.set(true);
        self.tried.set(app().hotkeys().of(Capture));
        self.timeout.stop();
        if self.tried.get().is_none() { self.step(strings::FIRST_RUN_NO_KEY, strings::FIRST_RUN_NO_KEY_TEXT, strings::FIRST_RUN_CHOOSE, choose_keys, strings::FIRST_RUN_LATER, Self::close); return; }
        self.step(&strings::format(strings::FIRST_RUN_TRY, &[&self.label()]), strings::FIRST_RUN_TRY_TEXT, strings::FIRST_RUN_SKIP, Self::close, strings::FIRST_RUN_CHOOSE, choose_keys);
        let w = Rc::downgrade(self);
        self.timeout.start(slint::TimerMode::SingleShot, PATIENCE, move || if let Some(w) = w.upgrade() { w.missed(); });
    }

    fn missed(self: &Rc<Self>) {
        let title = strings::format(strings::FIRST_RUN_MISSED, &[&self.label()]);
        if self.tried.get().is_some_and(Hotkey::is_print_screen) {
            let other = label(REPLACEMENT);
            self.step(&title, &strings::format(strings::FIRST_RUN_MISSED_TEXT, &[&other]), &strings::format(strings::FIRST_RUN_USE, &[&other]), Self::refuse, strings::FIRST_RUN_RETRY, Self::attempt);
        } else { self.step(&title, strings::FIRST_RUN_MISSED_OTHER, strings::FIRST_RUN_CHOOSE, choose_keys, strings::FIRST_RUN_RETRY, Self::attempt); }
    }

    fn step(&self, heading: &str, body: &str, first: &str, on_first: Act, second: &str, on_second: Act) {
        self.ui.set_heading(heading.into());
        self.ui.set_body(body.into());
        self.ui.set_first(first.into());
        self.ui.set_second(second.into());
        self.primary.set(on_first);
        self.secondary.set(on_second);
    }
}
