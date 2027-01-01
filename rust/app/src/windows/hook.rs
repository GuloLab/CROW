//! Hook clavier limité à Impr. écran. Les autres touches sont transmises sans être lues ni retenues.
use crow_core::{hotkey::{Modifiers, PrintScreenRules}, log};
use std::sync::{Arc, Mutex, atomic::{AtomicU16, Ordering::Relaxed}, mpsc};
use windows::Win32::{Foundation::*, System::{LibraryLoader::GetModuleHandleW, Threading::*}, UI::{Input::KeyboardAndMouse::*, WindowsAndMessaging::*}};

const REINSTALL: u32 = WM_APP + 1;
type Pressed = Box<dyn Fn(Modifiers) + Send>;
struct Shared { rules: PrintScreenRules, taken: Arc<AtomicU16>, pressed: Pressed }
static SHARED: Mutex<Option<Shared>> = Mutex::new(None); // la fonction appelée par Windows ne reçoit rien d'autre

pub struct Hook { thread: u32 }

impl Hook {
    /// `pressed` est appelée sur le fil du hook : elle doit rendre la main aussitôt.
    pub fn new(taken: Arc<AtomicU16>, pressed: impl Fn(Modifiers) + Send + 'static) -> Hook {
        *SHARED.lock().expect("hook") = Some(Shared { rules: PrintScreenRules::default(), taken, pressed: Box::new(pressed) });
        let (to, id) = mpsc::channel();
        // Fil réservé au hook : Windows ignore, puis retire sans prévenir, un hook trop lent.
        std::thread::Builder::new().name("CROW Impr. écran".into()).spawn(move || unsafe {
            let _ = SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
            let mut hook = install();
            SetTimer(None, 0, 5 * 60 * 1000, None);
            let _ = to.send(GetCurrentThreadId());
            let mut m = MSG::default();
            while GetMessageW(&mut m, None, 0, 0).0 > 0 {
                if m.message != WM_TIMER && m.message != REINSTALL { continue; }
                // Un retrait par Windows ne se détecte pas : le hook est reposé. Aucun appui n'est servi entre les deux lignes, le fil étant occupé.
                let old = std::mem::replace(&mut hook, install());
                if let Some(old) = old { let _ = UnhookWindowsHookEx(old); }
            }
            if let Some(hook) = hook { let _ = UnhookWindowsHookEx(hook); }
        }).expect("fil du hook");
        Hook { thread: id.recv().unwrap_or(0) }
    }
    /// Au retour d'une veille ou d'une session verrouillée.
    pub fn reinstall(&self) { self.post(REINSTALL); }
    fn post(&self, message: u32) { unsafe { let _ = PostThreadMessageW(self.thread, message, WPARAM(0), LPARAM(0)); } }
}
impl Drop for Hook { fn drop(&mut self) { self.post(WM_QUIT); } }

fn install() -> Option<HHOOK> {
    unsafe { GetModuleHandleW(None).and_then(|m| SetWindowsHookExW(WH_KEYBOARD_LL, Some(on_key), Some(m.into()), 0)) }.inspect_err(|e| log::error("Hook clavier refusé", e)).ok()
}

unsafe extern "system" fn on_key(code: i32, w: WPARAM, l: LPARAM) -> LRESULT {
    if code >= 0 && let key = unsafe { &*(l.0 as *const KBDLLHOOKSTRUCT) } && key.vkCode == VK_SNAPSHOT.0 as u32 && let Ok(mut all) = SHARED.lock() && let Some(shared) = all.as_mut() {
        let modifiers = pressed();
        let down = matches!(w.0 as u32, WM_KEYDOWN | WM_SYSKEYDOWN);
        let (consume, trigger) = shared.rules.decide(down, modifiers, key.time, shared.taken.load(Relaxed));
        if trigger { (shared.pressed)(modifiers); }
        if consume { return LRESULT(1); }
    }
    unsafe { CallNextHookEx(None, code, w, l) }
}

/// Cette touche est enfoncée à cet instant, quelle que soit l'application qui a le clavier.
pub fn is_down(key: u8) -> bool { unsafe { GetAsyncKeyState(key as i32) < 0 } }

pub fn pressed() -> Modifiers {
    let down = |k: VIRTUAL_KEY| is_down(k.0 as u8);
    [(down(VK_MENU), Modifiers::ALT), (down(VK_CONTROL), Modifiers::CONTROL), (down(VK_SHIFT), Modifiers::SHIFT), (down(VK_LWIN) || down(VK_RWIN), Modifiers::WINDOWS)].into_iter().filter(|m| m.0).fold(Modifiers::NONE, |all, m| all | m.1)
}
