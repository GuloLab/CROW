//! Ce que filme une vidéo, vu de Windows : les écrans que touche la zone, ou la fenêtre suivie, et la souris et le clavier au-dessus.
use super::{hwnd, screens, snapshot};
use crate::{frozen::Display, names::TEST, overlay::selector::RecordTarget};
use crow_core::PixelRect;
use crow_media::windows::{device::item, film::*};
use std::{io, sync::{Mutex, PoisonError}};
use windows::{Win32::{Foundation::POINT, UI::{Input::KeyboardAndMouse::GetAsyncKeyState, WindowsAndMessaging::*}}, core::Result};

/// Dessins à l'écran ouverts : poignée, et place sur le bureau. Ils sont posés dans la vidéo d'une fenêtre, dont l'image ne les contient pas.
pub static DRAWINGS: Mutex<Vec<(isize, PixelRect)>> = Mutex::new(vec![]);

/// Ce qui manque pour filmer, à dire à l'utilisateur. Windows a toujours ce qu'il faut.
pub fn missing() -> Option<String> { None }

/// Sous Wayland, demande d'abord au bureau ce qu'il faut filmer, puis le lui rend.
pub async fn agree(_target: RecordTarget, _pointer: bool) -> crow_core::Result<bool> { Ok(true) }
pub const fn forget() {}

/// Souris de gaucher.
pub fn swapped() -> bool { unsafe { GetSystemMetrics(SM_SWAPBUTTON) != 0 } }

/// À ouvrir sur le fil de la vidéo. `pointer` : le filmer.
pub fn scene(target: RecordTarget, pointer: bool) -> Box<dyn FnOnce() -> io::Result<Box<dyn Scene>> + Send> {
    Box::new(move || Ok(Box::new(Desk { target, pointer, displays: vec![] })))
}

struct Desk { target: RecordTarget, pointer: bool, displays: Vec<Display> }

/// D'un essai automatique, rien de l'écran n'est filmé.
fn view(handle: isize, window: bool, place: PixelRect, look: Look) -> Result<View> {
    Ok(View { item: if TEST.is_some() { None } else { Some(item(handle, window)?) }, place, look })
}

impl Scene for Desk {
    fn zone(&self) -> Option<PixelRect> { (self.target.window == 0).then_some(self.target.zone) }
    fn scale(&self) -> f64 {
        if self.target.window != 0 { screens::of(self.target.window).map_or(1.0, |d| d.scale) } else { self.displays.iter().map(|d| d.scale).fold(1.0, f64::max) }
    }
    fn has_pointer(&self) -> bool { self.pointer }

    fn views(&mut self) -> Result<Vec<View>> {
        if self.target.window != 0 {
            let size = snapshot::bounds(self.target.window).unwrap_or(self.target.zone); // l'image de Windows donnera la vraie
            return Ok(vec![view(self.target.window, true, PixelRect::new(0, 0, size.width, size.height), self.look())?]);
        }
        self.displays = screens::all().into_iter().filter(|d| !d.bounds.intersect(self.target.zone).is_empty()).collect();
        self.displays.iter().map(|d| view(d.handle, false, d.bounds, Look { hdr: d.white.is_some(), white: d.white.unwrap_or(0.0) })).collect()
    }

    // L'élément de Windows.Graphics.Capture ne le dit jamais ici : il lui faudrait un fil à messages.
    fn is_gone(&mut self, second: bool) -> bool {
        if self.target.window != 0 { !unsafe { IsWindow(Some(hwnd(self.target.window))) }.as_bool() } else { second && !self.displays.iter().all(screens::is_current) }
    }

    /// Le blanc dépend de l'écran où se trouve la fenêtre.
    fn look(&mut self) -> Look {
        let all = screens::all();
        if all.iter().all(|d| d.white.is_none()) { return Look::default(); }
        Look { hdr: true, white: screens::of(self.target.window).and_then(|d| d.white).unwrap_or(1.0) }
    }

    fn drawings(&mut self) -> Vec<(isize, PixelRect)> {
        let all = DRAWINGS.lock().unwrap_or_else(PoisonError::into_inner);
        if all.is_empty() { return vec![]; }
        let Some(b) = snapshot::bounds(self.target.window) else { return vec![] };
        all.iter().map(|(h, r)| (*h, PixelRect { x: r.x - b.x, y: r.y - b.y, ..*r })).collect()
    }

    fn input(&mut self) -> Input {
        let pointer = screens::mouse();
        unsafe {
            let on = WindowFromPoint(POINT { x: pointer.0, y: pointer.1 });
            if self.target.window == 0 {
                let mut affinity = 0;
                let unseen = GetWindowDisplayAffinity(on, &mut affinity).is_ok() && affinity == WDA_EXCLUDEFROMCAPTURE.0;
                return Input { pointer, inside: !unseen, typing: true, origin: (self.target.zone.x, self.target.zone.y) };
            }
            let window = hwnd(self.target.window);
            let b = snapshot::bounds(self.target.window).unwrap_or_default();
            Input { pointer, inside: GetAncestor(on, GA_ROOT) == window, typing: GetAncestor(GetForegroundWindow(), GA_ROOTOWNER) == window, origin: (b.x, b.y) }
        }
    }

    /// Le clavier n'est ni retenu ni suivi : chaque touche est regardée à l'instant d'une image.
    fn key(&mut self, key: u16) -> (bool, bool) {
        if TEST.is_some() { return (false, false); }
        let state = unsafe { GetAsyncKeyState(key as i32) };
        (state < 0, state & 1 != 0)
    }
}
