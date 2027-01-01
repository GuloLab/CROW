//! Fenêtre « message seul » de CROW : raccourcis généraux, relais administrateur, et signaux de Windows que les fenêtres n'entendent pas.
use super::{hook::Hook, wide};
use crate::{names::TEST, ui};
use crow_core::{hotkey::{self, Hotkey, HotkeyAction, HotkeyResult, Key, Modifiers, relay}, log};
use std::{cell::{Cell, RefCell}, collections::BTreeMap, rc::Rc, sync::{Arc, atomic::{AtomicU16, Ordering::Relaxed}}};
use windows::{Win32::{Foundation::*, System::{LibraryLoader::GetModuleHandleW, Power::RegisterSuspendResumeNotification, RemoteDesktop::*, Threading::{OpenMutexW, SYNCHRONIZATION_SYNCHRONIZE}}, UI::{Input::KeyboardAndMouse::*, WindowsAndMessaging::*}}, core::{PCWSTR, w}};

/// Session verrouillée, ou rendue.
#[derive(Clone, Copy, PartialEq)]
pub enum Signal { Locked, Back }

type Recorder = Rc<dyn Fn(Hotkey)>;

pub struct Hotkeys {
    window: HWND,
    active: RefCell<BTreeMap<HotkeyAction, (Hotkey, i32)>>,
    taken: Arc<AtomicU16>,
    run: Box<dyn Fn(HotkeyAction)>,
    signal: Box<dyn Fn(Signal)>,
    hook: RefCell<Option<Hook>>,
    recorder: RefCell<Option<Recorder>>,
    last: Cell<i32>,
    relay: u32,
    enter: RefCell<Option<Rc<dyn Fn()>>>,
}

const ENTER: i32 = 0x7000; // les autres numéros partent de 1
/// Pendant un essai, celui qu'une autre application est censée tenir : Ctrl+Alt+F11.
const REFUSED: Hotkey = Hotkey::new(Modifiers::from_bits(3), Key::F11);

thread_local!(static HERE: RefCell<Option<Rc<Hotkeys>>> = const { RefCell::new(None) });

/// Le relais administrateur tourne dans cette session : il fait aussi passer Impr. écran devant les programmes administrateur.
pub fn relay_runs() -> bool {
    if TEST.is_some() { return false; }
    match unsafe { OpenMutexW(SYNCHRONIZATION_SYNCHRONIZE, false, PCWSTR(wide(relay::MUTEX).as_ptr())) } {
        Ok(mutex) => { unsafe { let _ = CloseHandle(mutex); } true }
        Err(e) => e.code() == E_ACCESSDENIED, // cas normal : il existe, mais appartient à un programme administrateur
    }
}

/// Fenêtre qui n'apparaît jamais et reçoit ce que Windows adresse à CROW.
pub fn ears() -> HWND { HERE.with_borrow(|h| h.as_ref().map_or_else(Default::default, |h| h.window)) }

impl Hotkeys {
    /// `name` : celui que le relais cherche, ou un autre pour la version d'essai.
    pub fn start(name: &str, run: impl Fn(HotkeyAction) + 'static, signal: impl Fn(Signal) + 'static) -> Rc<Hotkeys> {
        let window = unsafe {
            let module = GetModuleHandleW(None).unwrap_or_default();
            let class = w!("CrowOreilles");
            RegisterClassW(&WNDCLASSW { lpfnWndProc: Some(procedure), hInstance: module.into(), lpszClassName: class, ..Default::default() });
            CreateWindowExW(WINDOW_EX_STYLE(0), class, PCWSTR(wide(name).as_ptr()), WINDOW_STYLE(0), 0, 0, 0, 0, Some(HWND_MESSAGE), None, Some(module.into()), None).unwrap_or_default()
        };
        unsafe {
            let _ = WTSRegisterSessionNotification(window, NOTIFY_FOR_THIS_SESSION);
            let _ = RegisterSuspendResumeNotification(HANDLE(window.0), DEVICE_NOTIFY_WINDOW_HANDLE); // une fenêtre de messages ne reçoit pas ceux que Windows diffuse
        }
        let relay = unsafe { RegisterWindowMessageW(PCWSTR(wide(relay::MESSAGE).as_ptr())) };
        let all = Rc::new(Hotkeys { window, active: RefCell::default(), taken: Arc::default(), run: Box::new(run), signal: Box::new(signal), hook: RefCell::default(), recorder: RefCell::default(), last: Cell::new(0), relay, enter: RefCell::default() });
        HERE.set(Some(all.clone()));
        all
    }

    /// Pendant la saisie d'un raccourci, ceux de CROW sont rendus ici au lieu d'agir. `None` pour revenir à la normale.
    pub fn record(&self, recorder: Option<Recorder>) { self.recorder.replace(recorder); self.update_hook(); }
    pub fn of(&self, action: HotkeyAction) -> Option<Hotkey> { self.active.borrow().get(&action).map(|a| a.0) }
    pub fn owner(&self, hotkey: Hotkey) -> Option<HotkeyAction> { self.active.borrow().iter().find(|(_, a)| a.0 == hotkey).map(|(action, _)| *action) }

    /// Le nouveau raccourci est pris avant de rendre l'ancien : en cas de refus, rien n'a changé.
    pub fn set(&self, action: HotkeyAction, wanted: Option<Hotkey>) -> HotkeyResult {
        let mut id = 0;
        if let Some(h) = wanted {
            if let Some(told) = hotkey::check(action, h, self.owner(h)) { return told; }
            if !h.is_print_screen() {
                id = self.last.get() + 1;
                self.last.set(id);
                if !self.register(id, h) { return HotkeyResult::UsedElsewhere; }
            }
        }
        self.release(action);
        if let Some(h) = wanted { self.active.borrow_mut().insert(action, (h, id)); }
        self.update_hook();
        HotkeyResult::Ok
    }

    /// Réserve la touche Entrée à CROW, ou la rend. Faux si une autre application la tient.
    pub fn borrow_enter(&self, act: Option<Rc<dyn Fn()>>) -> bool {
        let taken = match &act { Some(_) if TEST.is_some() => true, Some(_) => unsafe { RegisterHotKey(Some(self.window), ENTER, MOD_NOREPEAT, VK_RETURN.0 as u32).is_ok() }, None => { unsafe { let _ = UnregisterHotKey(Some(self.window), ENTER); } false } };
        self.enter.replace(act.filter(|_| taken));
        taken
    }

    fn register(&self, id: i32, h: Hotkey) -> bool {
        if TEST.is_some() { return h != REFUSED; } // un raccourci vaut pour tous les bureaux : l'utilisateur perdrait le sien
        let m = h.modifiers;
        let mut flags = MOD_NOREPEAT;
        for (one, flag) in [(Modifiers::CONTROL, MOD_CONTROL), (Modifiers::SHIFT, MOD_SHIFT), (Modifiers::ALT, MOD_ALT), (Modifiers::WINDOWS, MOD_WIN)] { if m.intersects(one) { flags |= flag; } }
        unsafe { RegisterHotKey(Some(self.window), id, flags, h.key.code() as u32).is_ok() }
    }

    fn release(&self, action: HotkeyAction) {
        if let Some((_, id)) = self.active.borrow_mut().remove(&action) && id != 0 { unsafe { let _ = UnregisterHotKey(Some(self.window), id); } }
    }

    fn update_hook(&self) {
        let recording = self.recorder.borrow().is_some();
        let mine = hotkey::taken_mask(self.active.borrow().values().filter(|a| a.0.is_print_screen()).map(|a| a.0.modifiers));
        let (none, taken) = (mine == 0, if recording { hotkey::ALL_TAKEN } else { mine });
        unsafe { let _ = SetPropW(self.window, PCWSTR(wide(relay::TAKEN).as_ptr()), Some(HANDLE(taken as usize as _))); }
        self.taken.store(taken, Relaxed);
        let mut hook = self.hook.borrow_mut();
        if none && !recording { *hook = None; }
        else if hook.is_none() { *hook = Some(Hook::new(self.taken.clone(), |m| ui::post(move || { if let Some(h) = HERE.with_borrow(Clone::clone) { h.print_screen(m); } }))); }
    }

    fn print_screen(&self, modifiers: Modifiers) {
        let hotkey = Hotkey::new(modifiers, Key::SNAPSHOT);
        let recorder = self.recorder.borrow().clone();
        if let Some(r) = recorder { r(hotkey); } else if let Some(action) = self.owner(hotkey) { (self.run)(action); }
    }

    fn message(&self, message: u32, w: WPARAM, _: LPARAM) -> bool {
        if message == WM_HOTKEY && w.0 as i32 == ENTER {
            let act = self.enter.borrow().clone();
            if let Some(act) = act { act(); }
        } else if message == WM_HOTKEY {
            let found = self.active.borrow().iter().find(|(_, a)| a.1 == w.0 as i32).map(|(action, a)| (*action, a.0));
            let recorder = self.recorder.borrow().clone();
            if let Some((action, hotkey)) = found { if let Some(r) = recorder { r(hotkey); } else { (self.run)(action); } }
        } else if message == self.relay && self.relay != 0 {
            log::info("Impr. écran reçue du relais");
            self.print_screen(Modifiers::from_bits(w.0 as u8 & 15));
        } else if message == WM_WTSSESSION_CHANGE {
            match w.0 as u32 {
                WTS_SESSION_LOCK => (self.signal)(Signal::Locked),
                WTS_SESSION_UNLOCK => { if let Some(h) = &*self.hook.borrow() { h.reinstall(); } (self.signal)(Signal::Back); }
                _ => {}
            }
        } else if message == WM_POWERBROADCAST {
            if w.0 as u32 == PBT_APMRESUMEAUTOMATIC && let Some(h) = &*self.hook.borrow() { h.reinstall(); }
        } else { return false; }
        true
    }

    /// Rend les raccourcis à Windows.
    pub fn stop(&self) {
        let all: Vec<_> = self.active.borrow().keys().copied().collect();
        for action in all { self.release(action); }
        self.hook.replace(None);
        unsafe {
            let _ = RemovePropW(self.window, PCWSTR(wide(relay::TAKEN).as_ptr()));
            let _ = WTSUnRegisterSessionNotification(self.window);
        }
    }
}

unsafe extern "system" fn procedure(window: HWND, message: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    // Emprunté, puis rendu avant d'agir : l'action peut elle-même poser un raccourci.
    if let Some(h) = HERE.try_with(|h| h.try_borrow().ok().and_then(|h| h.clone())).ok().flatten() && h.window == window && super::guard(|| h.message(message, w, l)) { return LRESULT(0); }
    unsafe { DefWindowProcW(window, message, w, l) }
}

