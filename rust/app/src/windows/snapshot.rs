//! Fenêtres visibles à un instant donné, de la plus haute à la plus basse.
use super::{hwnd, screens, text};
use crate::frozen::WindowInfo;
use crow_core::PixelRect;
use windows::{Win32::{Foundation::*, Graphics::Dwm::*, System::Threading::GetCurrentProcessId, UI::WindowsAndMessaging::*}, core::BOOL};

pub fn take() -> Vec<WindowInfo> {
    unsafe extern "system" fn each(window: HWND, to: LPARAM) -> BOOL {
        if is_candidate(window) && let Some(bounds) = bounds(window.0 as isize) {
            unsafe { (*(to.0 as *mut Vec<WindowInfo>)).push(WindowInfo { handle: window.0 as isize, bounds, protected: affinity(window) != 0 }) };
        }
        true.into()
    }
    let mut list: Vec<WindowInfo> = vec![];
    unsafe { let _ = EnumWindows(Some(each), LPARAM(&raw mut list as isize)); }
    list
}

pub fn affinity(window: HWND) -> u32 { let mut a = 0; unsafe { let _ = GetWindowDisplayAffinity(window, &mut a); } a }

fn is_candidate(window: HWND) -> bool {
    unsafe {
        if !IsWindowVisible(window).as_bool() || IsIconic(window).as_bool() { return false; }
        let mut cloaked = 0i32; // applications suspendues, autres bureaux virtuels
        if DwmGetWindowAttribute(window, DWMWA_CLOAKED, &raw mut cloaked as _, 4).is_ok() && cloaked != 0 { return false; }
        // Surcouches de jeu, de pilote ou de messagerie : elles couvrent l'écran, mais laissent passer les clics.
        let style = ex_style(window.0 as isize);
        if style.contains(WS_EX_TRANSPARENT) { return false; }
        if style.contains(WS_EX_LAYERED) {
            let (mut alpha, mut flags) = (255u8, LAYERED_WINDOW_ATTRIBUTES_FLAGS(0));
            if GetLayeredWindowAttributes(window, None, Some(&mut alpha), Some(&mut flags)).is_ok() && flags.contains(LWA_ALPHA) && alpha == 0 { return false; }
        }
        // Barres de CROW absentes des captures : les choisir donnerait une image de ce qu'elles cachent.
        let mut owner = 0;
        if affinity(window) == WDA_EXCLUDEFROMCAPTURE.0 && GetWindowThreadProcessId(window, Some(&mut owner)) != 0 && owner == GetCurrentProcessId() { return false; }
        // Le bureau couvre tous les écrans : sur lui, c'est l'écran visé qui est proposé.
        let mut name = [0u16; 16];
        GetClassNameW(window, &mut name);
        !matches!(text(&name).as_str(), "Progman" | "WorkerW")
    }
}

pub fn ex_style(window: isize) -> WINDOW_EX_STYLE { WINDOW_EX_STYLE(unsafe { GetWindowLongW(hwnd(window), GWL_EXSTYLE) } as u32) }

/// Cadre visible, sans l'ombre ni la bordure invisible.
pub fn bounds(window: isize) -> Option<PixelRect> {
    let mut r = RECT::default();
    unsafe {
        if DwmGetWindowAttribute(hwnd(window), DWMWA_EXTENDED_FRAME_BOUNDS, &raw mut r as _, size_of::<RECT>() as u32).is_err() { GetWindowRect(hwnd(window), &mut r).ok()?; }
    }
    Some(screens::rect(r)).filter(|r| !r.is_empty())
}

/// Faux si une demande d'autorisation ou l'écran de verrouillage cache le bureau.
pub fn desktop_is_shown() -> bool {
    use windows::Win32::System::StationsAndDesktops::*;
    unsafe { OpenInputDesktop(DESKTOP_CONTROL_FLAGS(0), false, DESKTOP_READOBJECTS).map(|d| { let _ = CloseDesktop(d); }).is_ok() }
}

/// Ce que montre l'étape d'un guide : la fenêtre cliquée, avec celle d'où vient un menu ; sur le bureau ou la barre des tâches, l'écran. `None` pour une fenêtre de CROW (CAP-20).
pub fn shown_at((x, y): (i32, i32)) -> Option<PixelRect> {
    if crate::names::TEST.is_some() { return super::screens::all().into_iter().find(|d| d.bounds.contains(x, y)).map(|d| PixelRect::new(x - 300, y - 200, 800, 500).intersect(d.bounds)); } // les seules fenêtres de l'essai sont les siennes
    let owner = |w: HWND| { let mut p = 0; if unsafe { GetWindowThreadProcessId(w, Some(&mut p)) } == 0 { 0 } else { p } };
    let window = unsafe { GetAncestor(WindowFromPoint(POINT { x, y }), GA_ROOT) };
    let mine = owner(window);
    if mine == 0 || mine == std::process::id() { return None; }
    let screen = super::screens::all().into_iter().find(|d| d.bounds.contains(x, y))?.bounds;
    let mut class = [0; 32];
    let length = unsafe { GetClassNameW(window, &mut class) } as usize;
    if ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"].contains(&String::from_utf16_lossy(&class[..length]).as_str()) { return Some(screen); }
    let mut zone = bounds(window.0 as isize)?;
    let active = unsafe { GetForegroundWindow() };
    if active != window && owner(active) == mine && let Some(b) = bounds(active.0 as isize) { zone = zone.union(b); }
    Some(zone.intersect(screen)).filter(|z| !z.is_empty())
}
