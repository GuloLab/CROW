//! Ce que CROW demande à un bureau Linux, sous les mêmes noms que le dossier `windows`. Seul endroit du programme, avec lui, où `unsafe` est permis.
//! Ses fenêtres passent toujours par X11 : celui du bureau, ou XWayland sous Wayland, où l'image de l'écran vient des portails.
#![allow(unsafe_code)]

pub mod bus;
pub mod capture;
pub mod cast;
pub mod clipboard;
pub mod drag;
pub mod elements;
#[path = "../windows/fake.rs"]
pub mod fake;
pub mod film;
pub mod foreground;
pub mod hook;
pub mod hotkeys;
pub mod ocr;
pub mod pointer;
pub mod portal;
pub mod screens;
pub mod shell;
pub mod single;
pub mod snapshot;
pub mod surface;
pub mod titlebar;
pub mod tray;
pub mod video_preview;
pub mod watch;
pub mod x11;

use std::sync::LazyLock;

/// Sous Wayland, aucun programme ne voit l'écran, ni les fenêtres, ni les touches des autres : il le demande au bureau, ou s'en passe.
pub fn is_wayland() -> bool {
    static WAYLAND: LazyLock<bool> = LazyLock::new(|| std::env::var_os("WAYLAND_DISPLAY").is_some_and(|v| !v.is_empty()));
    *WAYLAND
}

/// Numéro X11 d'une fenêtre de winit ; 0 si elle n'en a pas.
pub fn hwnd_of(window: &slint::winit_030::winit::window::Window) -> isize {
    use slint::winit_030::winit::raw_window_handle::{HasWindowHandle, RawWindowHandle};
    match window.window_handle().map(|h| h.as_raw()) { Ok(RawWindowHandle::Xlib(h)) => h.window as isize, Ok(RawWindowHandle::Xcb(h)) => h.window.get() as isize, _ => 0 }
}
