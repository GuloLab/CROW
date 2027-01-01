//! Icône de la zone de notification.
use super::shell;
use crow_core::log;
use std::cell::{Cell, RefCell};
use windows::{Win32::{Foundation::*, System::LibraryLoader::GetModuleHandleW, UI::{HiDpi::*, Shell::*, WindowsAndMessaging::*}}, core::{PCWSTR, w}};

const CALLBACK: u32 = WM_APP + 1;

#[derive(Clone, Copy, PartialEq)]
pub enum TrayEvent {
    Clicked, Menu, Told, Colors, Displays,
    /// Windows ferme la session : il ne reste que le temps de cet appel.
    Ending,
}

#[derive(Clone, Copy, Default, PartialEq)]
pub enum Look { #[default] Rest, Recording, Paused }

/// Les six dessins, joints au programme.
const ICONS: [[&[u8]; 2]; 3] = [
    [include_bytes!("../../../../branding/ico/crow-tray-repos-theme-clair.ico"), include_bytes!("../../../../branding/ico/crow-tray-repos-theme-sombre.ico")],
    [include_bytes!("../../../../branding/ico/crow-tray-enregistrement-theme-clair.ico"), include_bytes!("../../../../branding/ico/crow-tray-enregistrement-theme-sombre.ico")],
    [include_bytes!("../../../../branding/ico/crow-tray-pause-theme-clair.ico"), include_bytes!("../../../../branding/ico/crow-tray-pause-theme-sombre.ico")],
];

pub struct Tray { window: HWND, icon: Cell<HICON>, look: Cell<Look>, tip: RefCell<String>, created: u32, heard: Box<dyn Fn(TrayEvent)> }
thread_local!(static HERE: RefCell<Option<std::rc::Rc<Tray>>> = const { RefCell::new(None) });

/// La zone de notification existe toujours sous Windows.
pub fn is_there() -> bool { true }

impl Tray {
    pub fn start(tip: &str, heard: impl Fn(TrayEvent) + 'static) -> std::rc::Rc<Tray> {
        let window = unsafe {
            let module = GetModuleHandleW(None).unwrap_or_default();
            let class = w!("CrowIcone");
            RegisterClassW(&WNDCLASSW { lpfnWndProc: Some(procedure), hInstance: module.into(), lpszClassName: class, ..Default::default() });
            // Fenêtre ordinaire jamais affichée : une fenêtre « message seul » ne recevrait pas TaskbarCreated.
            CreateWindowExW(WS_EX_TOOLWINDOW, class, w!("CROW"), WS_POPUP, 0, 0, 0, 0, None, None, Some(module.into()), None).unwrap_or_default()
        };
        let created = unsafe { RegisterWindowMessageW(w!("TaskbarCreated")) };
        let tray = std::rc::Rc::new(Tray { window, icon: Cell::default(), look: Cell::default(), tip: RefCell::new(tip.into()), created, heard: Box::new(heard) });
        HERE.set(Some(tray.clone()));
        tray.add();
        tray
    }

    pub fn set(&self, look: Look, tip: &str) { self.look.set(look); self.tip.replace(tip.into()); self.refresh(); }

    pub fn notify(&self, title: &str, text: &str, _folder: bool) {
        let mut data = self.data(NIF_INFO);
        copy(title, &mut data.szInfoTitle);
        copy(text, &mut data.szInfo);
        unsafe { let _ = Shell_NotifyIconW(NIM_MODIFY, &data); }
    }

    fn add(&self) {
        self.load();
        let mut data = self.data(NIF_ICON | NIF_MESSAGE | NIF_TIP | NIF_SHOWTIP);
        unsafe {
            // Échec normal si la barre des tâches n'existe pas encore : TaskbarCreated rappellera cette fonction.
            if !Shell_NotifyIconW(NIM_ADD, &data).as_bool() { log::info("Icône refusée, en attente de la barre des tâches"); return; }
            data.Anonymous.uVersion = NOTIFYICON_VERSION_4;
            let _ = Shell_NotifyIconW(NIM_SETVERSION, &data);
        }
    }

    fn refresh(&self) { self.load(); unsafe { let _ = Shell_NotifyIconW(NIM_MODIFY, &self.data(NIF_ICON | NIF_TIP | NIF_SHOWTIP)); } }

    fn data(&self, flags: NOTIFY_ICON_DATA_FLAGS) -> NOTIFYICONDATAW {
        let mut data = NOTIFYICONDATAW { cbSize: size_of::<NOTIFYICONDATAW>() as u32, hWnd: self.window, uID: 1, uFlags: flags, uCallbackMessage: CALLBACK, hIcon: self.icon.get(), ..Default::default() };
        copy(&self.tip.borrow(), &mut data.szTip);
        data
    }

    /// Icône adaptée à la couleur et à l'échelle de la barre des tâches.
    fn load(&self) {
        let file = ICONS[self.look.get() as usize][usize::from(!shell::taskbar_is_light())];
        let size = unsafe {
            let dpi = FindWindowW(w!("Shell_TrayWnd"), PCWSTR::null()).map_or(96, |t| GetDpiForWindow(t)).max(96);
            GetSystemMetricsForDpi(SM_CXSMICON, dpi)
        };
        let Some(icon) = icon_from(file, size) else { log::info("Icône illisible"); return };
        let old = self.icon.replace(icon);
        if !old.is_invalid() { unsafe { let _ = DestroyIcon(old); } }
    }

    /// Le menu se ferme après un clic ailleurs seulement si CROW est au premier plan.
    pub fn lead(&self) { unsafe { let _ = SetForegroundWindow(self.window); } }

    pub fn remove(&self) { unsafe { let _ = Shell_NotifyIconW(NIM_DELETE, &self.data(NOTIFY_ICON_DATA_FLAGS(0))); } }
}

/// Dessin d'un fichier .ico dont la taille convient le mieux.
fn icon_from(file: &[u8], size: i32) -> Option<HICON> {
    let word = |at: usize| u16::from_le_bytes([file[at], file[at + 1]]) as usize;
    let long = |at: usize| u32::from_le_bytes([file[at], file[at + 1], file[at + 2], file[at + 3]]) as usize;
    let best = (0..word(4)).map(|i| 6 + 16 * i).min_by_key(|at| { let w = match file[*at] { 0 => 256, w => w as i32 }; if w >= size { w - size } else { 1000 + size - w } })?;
    let data = file.get(long(best + 12)..)?.get(..long(best + 8))?;
    unsafe { CreateIconFromResourceEx(data, true, 0x30000, size, size, LR_DEFAULTCOLOR).ok() }
}

/// Coupé à la taille qu'accepte Windows, sans casser un caractère en deux.
fn copy(text: &str, to: &mut [u16]) {
    let units: Vec<u16> = text.encode_utf16().collect();
    let room = to.len() - 1;
    to.fill(0);
    if units.len() <= room { to[..units.len()].copy_from_slice(&units); return; }
    let mut cut = room - 1;
    if (0xD800..0xDC00).contains(&units[cut - 1]) { cut -= 1; }
    to[..cut].copy_from_slice(&units[..cut]);
    to[cut] = '…' as u16;
}

unsafe extern "system" fn procedure(window: HWND, message: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    if let Some(t) = HERE.try_with(|h| h.try_borrow().ok().and_then(|h| h.clone())).ok().flatten() && t.window == window {
        if message == WM_QUERYENDSESSION { return LRESULT(1); }
        let tell = |event| super::guard(|| (t.heard)(event));
        if message == t.created { log::info("Barre des tâches recréée"); t.add(); }
        else if message == WM_DISPLAYCHANGE { t.refresh(); tell(TrayEvent::Displays); }
        else if message == WM_SETTINGCHANGE || message == WM_SYSCOLORCHANGE || message == WM_THEMECHANGED { t.refresh(); tell(TrayEvent::Colors); }
        else if message == WM_ENDSESSION { if w.0 != 0 { tell(TrayEvent::Ending); } return LRESULT(0); }
        else if message == CALLBACK {
            match (l.0 & 0xFFFF) as u32 {
                NIN_SELECT | 0x401 => tell(TrayEvent::Clicked), // 0x401 : touche Entrée ou Espace
                NIN_BALLOONUSERCLICK => tell(TrayEvent::Told),
                WM_CONTEXTMENU => tell(TrayEvent::Menu),
                _ => {}
            }
            return LRESULT(0);
        }
    }
    unsafe { DefWindowProcW(window, message, w, l) }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_long_message_is_cut_without_breaking_a_character() {
        let mut room = [0u16; 8];
        copy("abcde😀fg", &mut room);
        assert_eq!(super::super::text(&room), "abcde…");
        copy("court", &mut room);
        assert_eq!(super::super::text(&room), "court");
    }

    #[test]
    fn every_icon_of_the_tray_can_be_read() {
        for file in ICONS.iter().flatten() { for size in [16, 20, 24, 32, 48] { let icon = icon_from(file, size).expect("icône"); unsafe { let _ = DestroyIcon(icon); } } }
    }
}
