//! Premier plan et clavier.
use crate::names::TEST;
use super::fake;
use super::{hwnd, snapshot, surface};
use std::collections::HashSet;
use windows::Win32::{Foundation::*, Graphics::Dwm::DwmFlush, UI::{Input::KeyboardAndMouse::*, Shell::{DefSubclassProc, SetWindowSubclass}, WindowsAndMessaging::*}};

pub fn current() -> isize { unsafe { GetForegroundWindow().0 as isize } }
pub fn give(window: isize) { if window != 0 { unsafe { let _ = SetForegroundWindow(hwnd(window)); } } }

/// Met une fenêtre de CROW au premier plan, clavier compris. Windows ne l'accorde qu'au programme qui a reçu la dernière saisie ;
/// or la touche de capture est interceptée avant d'arriver à CROW, d'où un mouvement de souris nul. Faux si Windows refuse.
pub fn take(window: isize) -> bool {
    if TEST.is_none() { insist(window); }
    else { give(window); unsafe { let _ = FlashWindowEx(&FLASHWINFO { cbSize: size_of::<FLASHWINFO>() as u32, hwnd: hwnd(window), dwFlags: FLASHW_STOP, uCount: 0, dwTimeout: 0 }); } } // sur un bureau invisible Windows refuse, et la fenêtre clignoterait : active, inactive…
    unsafe { let _ = SetFocus(Some(hwnd(window))); }
    current() == window
}

/// Nombre de mouvements nuls qu'il a fallu. Plusieurs, car une vraie saisie peut arriver entre le mouvement et la demande, et reprendre ce droit.
fn insist(window: isize) -> Option<usize> {
    (0..10).find(|n| { if *n > 0 { unsafe { mouse_event(MOUSEEVENTF_MOVE, 0, 0, 0, 0); } } give(window); current() == window })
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

#[cfg(test)]
mod tests {
    use super::*;
    use std::{process::Command, thread::sleep, time::{Duration, Instant}};
    use windows::core::w;

    fn window(level: WINDOW_EX_STYLE) -> isize { unsafe { CreateWindowExW(level, w!("STATIC"), w!("essai"), WS_POPUP | WS_VISIBLE, 0, 0, 200, 200, None, None, None, None) }.expect("fenêtre").0 as isize }
    /// Traite les messages en attente : sans cela, Windows tiendrait la fenêtre pour bloquée.
    fn breathe() { let mut m = MSG::default(); unsafe { while PeekMessageW(&mut m, None, 0, 0, PM_REMOVE).as_bool() { DispatchMessageW(&m); } } }

    /// L'application d'à côté, lancée par l'essai suivant : au premier plan, pendant que la souris bouge sans arrêt.
    #[test]
    #[ignore = "lancé par l'essai suivant"]
    fn neighbour() {
        let end = Instant::now() + Duration::from_secs(60);
        insist(window(WINDOW_EX_STYLE(0)));
        while Instant::now() < end {
            for step in [1, -1] { unsafe { mouse_event(MOUSEEVENTF_MOVE, step, 0, 0, 0); } }
            breathe();
        }
    }

    #[test]
    #[ignore = "prend le clavier et bouge la souris : sur une machine où personne ne travaille"]
    fn a_window_takes_the_keyboard_from_another_program_while_the_mouse_moves() {
        let mine = window(WS_EX_TOPMOST);
        insist(mine);
        // Réglage d'un PC ordinaire, absent des serveurs : sans lui, Windows donne le premier plan à qui le demande.
        let mut before = 0u32;
        unsafe {
            SystemParametersInfoW(SPI_GETFOREGROUNDLOCKTIMEOUT, 0, Some((&raw mut before).cast()), Default::default()).unwrap();
            SystemParametersInfoW(SPI_SETFOREGROUNDLOCKTIMEOUT, 0, Some(200_000 as _), Default::default()).unwrap();
        }
        let mut other = Command::new(std::env::current_exe().unwrap()).args(["--ignored", "--exact", "windows::foreground::tests::neighbour"]).spawn().unwrap();
        let leads = |id: u32| { let mut now = 0; unsafe { GetWindowThreadProcessId(hwnd(current()), Some(&mut now)); } now == id };
        let end = Instant::now() + Duration::from_secs(40);
        let wait = || { while !leads(other.id()) && Instant::now() < end { breathe(); sleep(Duration::from_millis(1)); } leads(other.id()) };
        let ready = wait();
        let neighbour = current();
        // La souris bouge ailleurs, puis au-dessus de la fenêtre. Rang : mouvements nuls ; le dernier, les refus.
        let needed = [600, 100].map(|x| {
            unsafe { let _ = SetCursorPos(x, 100); }
            let mut needed = [0; 11];
            for _ in 0..200 {
                give(neighbour);
                if !wait() { break; }
                needed[insist(mine).unwrap_or(10)] += 1;
                breathe();
            }
            needed
        });
        other.kill().and_then(|()| other.wait()).unwrap();
        println!("Délai d'origine {before} ms. Mouvements nuls nécessaires, puis refus : {needed:?}");
        assert!(ready, "l'autre programme n'a pas eu le premier plan");
        for n in needed { assert_eq!((n.iter().sum::<i32>(), n[10]), (200, 0)); }
    }
}
