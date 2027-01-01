//! Ce que CROW demande à Windows. Seul dossier du programme où `unsafe` est permis.
#![allow(unsafe_code)]

pub mod capture;
pub mod clipboard;
pub mod drag;
pub mod elements;
pub mod fake;
pub mod film;
pub mod foreground;
pub mod hook;
pub mod hotkeys;
pub mod ocr;
pub mod pointer;
pub mod screens;
pub mod shell;
pub mod single;
pub mod snapshot;
pub mod surface;
pub mod tiff;
pub mod titlebar;
pub mod tray;
pub mod video_preview;
pub mod watch;

use windows::Win32::{Foundation::*, Graphics::Dwm::*};

/// Texte terminé par un zéro, comme Windows les attend.
pub fn wide(text: &str) -> Vec<u16> { text.encode_utf16().chain([0]).collect() }
pub fn text(s: &[u16]) -> String { String::from_utf16_lossy(&s[..s.iter().position(|c| *c == 0).unwrap_or(s.len())]) }

/// Poignée d'une fenêtre de winit ; 0 si elle n'en a pas.
pub fn hwnd_of(window: &slint::winit_030::winit::window::Window) -> isize {
    use slint::winit_030::winit::raw_window_handle::{HasWindowHandle, RawWindowHandle};
    match window.window_handle().map(|h| h.as_raw()) { Ok(RawWindowHandle::Win32(h)) => h.hwnd.get(), _ => 0 }
}
/// Propre à certains bureaux Linux.
pub const fn is_wayland() -> bool { false }
/// Windows ne laisse pas une erreur traverser une de ses fonctions : elle arrêterait tout sans rien enregistrer. Elle est retenue ici, et CROW s'arrête proprement.
pub fn guard<T: Default>(act: impl FnOnce() -> T) -> T { std::panic::catch_unwind(std::panic::AssertUnwindSafe(act)).unwrap_or_else(|_| { crate::app::crashed(); T::default() }) }

pub fn hwnd(handle: isize) -> HWND { HWND(handle as _) }

fn set_dwm<T>(window: isize, what: DWMWINDOWATTRIBUTE, value: T) {
    unsafe { let _ = DwmSetWindowAttribute(hwnd(window), what, &raw const value as _, size_of::<T>() as u32); } // échec sans suite : fenêtre fermée, ou Windows 10
}
