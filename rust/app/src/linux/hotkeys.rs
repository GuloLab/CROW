//! Raccourcis généraux, et verrouillage de la session. Le bureau prête à CROW les touches qu'il demande, jamais le reste du clavier, et les reprend quand CROW s'arrête, même brutalement.
use super::{bus, is_wayland, x11::{X, done, keyboard}};
use crate::{names::TEST, ui};
use crow_core::{hotkey::{self, Hotkey, HotkeyAction, HotkeyResult, Key, Modifiers}, log};
use std::{cell::RefCell, collections::BTreeMap, rc::Rc, sync::Arc};
use x11rb::{connection::Connection, protocol::{Event, xkb::{self, ConnectionExt as _}, xproto::*}};

/// Session verrouillée, ou rendue.
#[derive(Clone, Copy, PartialEq)]
pub enum Signal { Locked, Back }

type Recorder = Rc<dyn Fn(Hotkey)>;
type Heard = Rc<dyn Fn(Signal)>;

pub struct Hotkeys {
    x: Option<Arc<X>>, // sa propre connexion : un fil y attend les touches
    active: RefCell<BTreeMap<HotkeyAction, Hotkey>>,
    taken: RefCell<Vec<(Hotkey, Place)>>, // leur place au moment où elles ont été prises
    run: Box<dyn Fn(HotkeyAction)>,
    recorder: RefCell<Option<Recorder>>,
    enter: RefCell<Option<Rc<dyn Fn()>>>,
}

const ENTER: Hotkey = Hotkey::new(Modifiers::NONE, Key::RETURN);
/// Pendant un essai, celui qu'une autre application est censée tenir : Ctrl+Alt+F11.
const REFUSED: Hotkey = Hotkey::new(Modifiers::from_bits(3), Key::F11);
const LOCKS: [u16; 4] = [0, 2, 0x10, 0x12]; // Verr. maj, Verr. num : X11 distingue une touche selon ces voyants
const HELD: u16 = 1 | 4 | 8 | 0x40; // Maj, Ctrl, Alt, Super

thread_local!(static HERE: RefCell<Option<Rc<Hotkeys>>> = const { RefCell::new(None) });

impl Hotkeys {
    pub fn start(_name: &str, run: impl Fn(HotkeyAction) + 'static, signal: impl Fn(Signal) + 'static) -> Rc<Hotkeys> {
        thread_local!(static SIGNAL: RefCell<Option<Heard>> = const { RefCell::new(None) });
        SIGNAL.set(Some(Rc::new(signal)));
        // GNOME, KDE et les autres émettent le même signal, sous des noms différents.
        if let (None, Ok(rule)) = (&*TEST, zbus::MatchRule::builder().msg_type(zbus::message::Type::Signal).member("ActiveChanged")) {
            bus::watch(rule.build(), || {}, |m| if let Ok(on) = m.body().deserialize::<bool>() { ui::post(move || if let Some(s) = SIGNAL.with_borrow(Clone::clone) { s(if on { Signal::Locked } else { Signal::Back }); }); });
        }
        let x = if is_wayland() || TEST.is_some() { None } else { X::open().map(Arc::new) };
        if let Some(x) = x.clone() { std::thread::spawn(move || listen(&x)); }
        let all = Rc::new(Hotkeys { x, active: RefCell::default(), taken: RefCell::default(), run: Box::new(run), recorder: RefCell::default(), enter: RefCell::default() });
        HERE.set(Some(all.clone()));
        all
    }

    /// Pendant la saisie d'un raccourci, ceux de CROW sont rendus ici au lieu d'agir. `None` pour revenir à la normale.
    pub fn record(&self, recorder: Option<Recorder>) { self.recorder.replace(recorder); }
    pub fn of(&self, action: HotkeyAction) -> Option<Hotkey> { self.active.borrow().get(&action).copied() }
    pub fn owner(&self, hotkey: Hotkey) -> Option<HotkeyAction> { self.active.borrow().iter().find(|(_, h)| **h == hotkey).map(|(action, _)| *action) }

    /// Le nouveau raccourci est pris avant de rendre l'ancien : en cas de refus, rien n'a changé.
    pub fn set(&self, action: HotkeyAction, wanted: Option<Hotkey>) -> HotkeyResult {
        if let Some(h) = wanted {
            if let Some(told) = hotkey::check(action, h, self.owner(h)) { return told; }
            if !self.take(h) { return HotkeyResult::UsedElsewhere; }
        }
        let old = self.active.borrow_mut().remove(&action);
        if let Some(old) = old { self.give(old); }
        if let Some(h) = wanted { self.active.borrow_mut().insert(action, h); }
        HotkeyResult::Ok
    }

    /// Réserve la touche Entrée à CROW, ou la rend. Faux si une autre application la tient.
    pub fn borrow_enter(&self, act: Option<Rc<dyn Fn()>>) -> bool {
        let taken = act.is_some() && self.take(ENTER);
        if act.is_none() { self.give(ENTER); }
        self.enter.replace(act.filter(|_| taken));
        taken
    }

    /// Faux si le bureau ou une autre application tient déjà cette touche, ou si le clavier ne l'a pas.
    fn take(&self, h: Hotkey) -> bool {
        if TEST.is_some() { return h != REFUSED; }
        let Some((x, at)) = self.x.as_ref().and_then(|x| Some((x, place(x, h)?))).filter(|(_, at)| self.taken.borrow().iter().all(|t| t.1 != *at)) else { return false };
        self.taken.borrow_mut().push((h, at));
        let taken = LOCKS.iter().all(|l| done(x.c.grab_key(true, x.root, (at.1 | l).into(), at.0, GrabMode::ASYNC, GrabMode::ASYNC)));
        if !taken { self.give(h); }
        taken
    }
    fn give(&self, h: Hotkey) {
        let found = self.taken.borrow().iter().position(|t| t.0 == h);
        if let (Some(x), Some(i)) = (&self.x, found) { let (code, held) = self.taken.borrow_mut().swap_remove(i).1; for l in LOCKS { done(x.c.ungrab_key(code, x.root, (held | l).into())); } }
    }

    fn pressed(&self, at: Place) {
        let Some(hotkey) = self.taken.borrow().iter().find(|t| t.1 == at).map(|t| t.0) else { return };
        if hotkey == ENTER { let act = self.enter.borrow().clone(); if let Some(act) = act { act(); } return; }
        let (recorder, action) = (self.recorder.borrow().clone(), self.owner(hotkey));
        if let Some(r) = recorder { r(hotkey); } else if let Some(action) = action { (self.run)(action); }
    }

    /// Rend les raccourcis au bureau.
    pub fn stop(&self) { let all: Vec<_> = self.active.borrow_mut().values().copied().collect(); for h in all { self.give(h); } self.active.borrow_mut().clear(); }
}

/// Code de la touche sur ce clavier, et celles tenues avec elle.
type Place = (u8, u16);
fn place(x: &X, h: Hotkey) -> Option<Place> {
    let held = [(Modifiers::SHIFT, 1), (Modifiers::CONTROL, 4), (Modifiers::ALT, 8), (Modifiers::WINDOWS, 0x40)].into_iter().filter(|m| h.modifiers.intersects(m.0)).map(|m| m.1).sum();
    Some((keyboard(&x.c)?.code_of(h.key)?, held))
}

fn listen(x: &X) {
    // Une touche maintenue ne fait plus croire qu'elle est relâchée puis pressée : sa répétition ne compte pas.
    let _ = x.c.xkb_use_extension(1, 0).map(|v| v.reply());
    let detect = xkb::PerClientFlag::DETECTABLE_AUTO_REPEAT;
    let _ = x.c.xkb_per_client_flags(xkb::ID::USE_CORE_KBD.into(), detect, detect, xkb::BoolCtrl::default(), xkb::BoolCtrl::default(), xkb::BoolCtrl::default()).map(|v| v.reply());
    let mut down = 0;
    while let Ok(event) = x.c.wait_for_event() {
        match event {
            Event::KeyRelease(k) if k.detail == down => down = 0,
            Event::KeyPress(k) if k.detail != down => { down = k.detail; let state = u16::from(k.state) & HELD; ui::post(move || if let Some(h) = HERE.with_borrow(Clone::clone) { h.pressed((k.detail, state)); }); }
            _ => {}
        }
    }
    log::info("Bureau perdu, raccourcis avec lui");
}

/// Le relais administrateur n'existe que sous Windows.
pub fn relay_runs() -> bool { false }
