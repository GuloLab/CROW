//! Premier plan et clavier.
use crate::names::TEST;
use super::fake;
use super::{hwnd, snapshot, surface};
use std::collections::HashSet;
use windows::Win32::{Foundation::*, Graphics::Dwm::DwmFlush, UI::{Input::KeyboardAndMouse::*, Shell::{DefSubclassProc, SetWindowSubclass}, WindowsAndMessaging::*}};

pub fn current() -> isize { unsafe { GetForegroundWindow().0 as isize } }
pub fn give(window: isize) { if window != 0 { unsafe { let _ = SetForegroundWindow(hwnd(window)); } } }

/// Met une fenêtre de CROW au premier plan, clavier compris. Windows ne l'accorde qu'au programme qui a reçu la dernière saisie ;
/// or la touche de capture est interceptée avant d'arriver à CROW, d'où le mouvement de souris nul. Faux si Windows refuse.
pub fn take(window: isize) -> bool {
    give(window);
    if current() != window && TEST.is_none() {
        unsafe { mouse_event(MOUSEEVENTF_MOVE, 0, 0, 0, 0); }
        give(window);
    }
    else if TEST.is_some() { unsafe { let _ = FlashWindowEx(&FLASHWINFO { cbSize: size_of::<FLASHWINFO>() as u32, hwnd: hwnd(window), dwFlags: FLASHW_STOP, uCount: 0, dwTimeout: 0 }); } } // sur un bureau invisible Windows refuse, et la fenêtre clignoterait : active, inactive…
    unsafe { let _ = SetFocus(Some(hwnd(window))); }
    current() == window
}

/// Une fenêtre posée par-dessus tout. `quiet` : elle ne prend jamais le clavier, même cliquée. `cross` : le curseur du sélecteur.
/// Alt ou F10 n'y ouvrent pas de menu invisible, qui prendrait le clavier.
pub fn overlay(window: isize, quiet: bool, cross: bool) {
    unsafe extern "system" fn procedure(window: HWND, message: u32, w: WPARAM, l: LPARAM, _: usize, traits: usize) -> LRESULT {
        if message == WM_MOUSEACTIVATE && traits & 1 != 0 { return LRESULT(MA_NOACTIVATE as isize); }
        if message == WM_SYSCOMMAND && w.0 as u32 & 0xFFF0 == SC_KEYMENU { return LRESULT(0); }
        if message == WM_SETCURSOR && traits & 2 != 0 && l.0 as u32 & 0xFFFF == HTCLIENT && let Some(c) = super::pointer::cross() { unsafe { SetCursor(Some(c)); } return LRESULT(1); }
        unsafe { DefSubclassProc(window, message, w, l) }
    }
    unsafe { let _ = SetWindowSubclass(hwnd(window), Some(procedure), 1, usize::from(quiet) | usize::from(cross) << 1); }
}

/// Une question appartient à sa fenêtre : elle reste devant, et la fenêtre attend la réponse.
pub fn own(dialog: isize, owner: isize) {
    unsafe { SetWindowLongPtrW(hwnd(dialog), GWLP_HWNDPARENT, owner); let _ = EnableWindow(hwnd(owner), false); }
    if let Some(r) = surface::frame(owner) { surface::center(dialog, r); }
}
/// À appeler avant que la question ne disparaisse : sinon, Windows donnerait le clavier à une autre application.
pub fn free(owner: isize) { unsafe { let _ = EnableWindow(hwnd(owner), true); } give(owner); }

/// Vrai pour un événement qui ne doit pas parvenir à cette fenêtre : Windows s'en charge lui-même.
pub fn heard(_window: isize, _event: &slint::winit_030::winit::event::WindowEvent) -> bool { false }

/// Retire des fenêtres de l'écran sans rien changer à leur état. Au retour, il ne les montre plus : les fermer ou les réduire passerait par une animation, qui serait dans l'image.
/// `leave` : rendre le clavier à l'application du dessous, si l'attente est longue. Sinon, elle pourrait le reprendre au sélecteur juste après.
pub fn hide(windows: &[isize], leave: bool) {
    let mine: HashSet<isize> = windows.iter().copied().collect();
    let active = current();
    let next = (leave && mine.contains(&active)).then(|| snapshot::take().iter().skip_while(|w| w.handle != active).find(|w| !mine.contains(&w.handle)).map_or_else(|| unsafe { GetShellWindow().0 as isize }, |w| w.handle));
    for w in windows { surface::cloak(*w, true); }
    if let Some(next) = next { give(next); }
    unsafe { for _ in 0..2 { let _ = DwmFlush(); } } // attend l'image suivante de l'écran, puis qu'elle soit affichée
}
pub fn show(windows: &[isize]) { for w in windows { surface::cloak(*w, false); } }

/// Si cette fenêtre a le clavier, le rend à la fenêtre ordinaire la plus haute : ni la barre des tâches, ni une épingle.
pub fn leave(window: isize) {
    if current() != window { return; }
    let next = snapshot::take().into_iter().find(|w| w.handle != window && !snapshot::ex_style(w.handle).contains(WS_EX_TOPMOST));
    give(next.map_or_else(|| unsafe { GetShellWindow().0 as isize }, |w| w.handle));
}

/// Faux pour une fenêtre qui attend la réponse à une question.
pub fn is_enabled(window: isize) -> bool { unsafe { IsWindowEnabled(hwnd(window)).as_bool() } }


pub fn set_mouse(x: i32, y: i32) { if TEST.is_some() { fake::set_mouse(x, y); } else { unsafe { let _ = SetCursorPos(x, y); } } }
/// Crans de molette vers le bas, à l'endroit du pointeur.
pub fn wheel(notches: i32) { if TEST.is_some() { fake::wheel(notches); } else { unsafe { mouse_event(MOUSEEVENTF_WHEEL, 0, 0, -120 * notches, 0); } } }
