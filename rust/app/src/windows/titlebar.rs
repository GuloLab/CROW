//! Barre de titre où CROW pose ses propres commandes. Le déplacement, l'ancrage, les bords et le menu système restent ceux de Windows.
use super::{hwnd, screens};
use crow_core::PixelRect;
use std::{cell::Cell, rc::Rc};
use windows::Win32::{Foundation::*, UI::{HiDpi::*, Input::KeyboardAndMouse::*, Shell::{DefSubclassProc, SetWindowSubclass}, WindowsAndMessaging::*}};

/// Hauteur de la barre, et largeur d'un de ses trois boutons, en unités d'affichage.
pub const HEIGHT: f64 = 36.0;
pub const BUTTON: f64 = 46.0;
const BUTTON_HEIGHT: f64 = 30.0;

pub enum Said {
    /// Bouton sous la souris, et s'il est enfoncé. 0 : aucun ; 1 : réduire ; 2 : agrandir ; 3 : fermer.
    Button(i32, bool),
    /// L'utilisateur commence, ou finit, de déplacer ou de redimensionner la fenêtre.
    Moving(bool),
}

/// Vrai si le bureau dessine lui-même le nom et les trois boutons.
pub const FRAMED: bool = false;

pub struct Titlebar {
    /// Bord gauche et droit de ce qui se clique dans la barre, en unités d'affichage.
    pub clickable: Cell<(f64, f64)>,
    /// Plus petite taille, bordure comprise.
    pub least: Cell<(f64, f64)>,
    over: Cell<u32>,
    down: Cell<u32>,
    heard: Box<dyn Fn(Said)>,
}

impl Titlebar {
    /// Remplace la barre de titre de cette fenêtre jusqu'à sa destruction.
    pub fn attach(window: isize, least: (f64, f64), heard: impl Fn(Said) + 'static) -> Rc<Titlebar> {
        let bar = Rc::new(Titlebar { clickable: Cell::default(), least: Cell::new(least), over: Cell::new(0), down: Cell::new(0), heard: Box::new(heard) });
        unsafe {
            let _ = SetWindowSubclass(hwnd(window), Some(procedure), 2, Rc::into_raw(bar.clone()) as usize);
            let _ = SetWindowPos(hwnd(window), None, 0, 0, 0, 0, SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        bar
    }

    fn say(&self) {
        let (over, down) = (self.over.get(), self.down.get());
        super::guard(|| (self.heard)(Said::Button(match over { HTMINBUTTON => 1, HTMAXBUTTON => 2, HTCLOSE => 3, _ => 0 }, over != 0 && over == down)));
    }

    /// Endroit de la fenêtre sous ce point de l'écran. Rendre les vrais codes des boutons donne aussi les dispositions d'ancrage de Windows 11.
    fn part(&self, window: HWND, l: LPARAM) -> u32 {
        let (mut at, mut inside) = (POINT { x: l.0 as i16 as i32, y: (l.0 >> 16) as i16 as i32 }, RECT::default());
        unsafe { let _ = windows::Win32::Graphics::Gdi::ScreenToClient(window, &mut at); let _ = GetClientRect(window, &mut inside); }
        let scale = scale(window);
        let (x, y, width) = (at.x as f64 / scale, at.y as f64 / scale, inside.right as f64 / scale);
        let button = ((width - x) / BUTTON).floor();
        if y < BUTTON_HEIGHT && (0.0..3.0).contains(&button) && (y >= 1.0 || unsafe { IsZoomed(window).as_bool() }) { return [HTCLOSE, HTMAXBUTTON, HTMINBUTTON][button as usize]; }
        if y < 6.0 && !unsafe { IsZoomed(window).as_bool() } { return HTTOP; }
        if y < HEIGHT && !(self.clickable.get().0..self.clickable.get().1).contains(&x) { return HTCAPTION; }
        HTCLIENT
    }
}

/// Place de la fenêtre, bordure comprise.
pub fn place(window: isize) -> Option<PixelRect> { let mut r = RECT::default(); unsafe { GetWindowRect(hwnd(window), &mut r) }.ok().map(|()| screens::rect(r)) }
/// Hauteur de son contenu, barre de titre comprise.
pub fn inside(window: isize) -> i32 { let mut r = RECT::default(); unsafe { let _ = GetClientRect(hwnd(window), &mut r); } r.bottom }
pub fn put(window: isize, r: PixelRect) { unsafe { let _ = SetWindowPos(hwnd(window), None, r.x, r.y, r.width, r.height, SWP_NOZORDER | SWP_NOACTIVATE); } }
/// Ni agrandie, ni réduite, ni ancrée à un bord : sa taille est celle de CROW ou de l'utilisateur.
pub fn is_free(window: isize) -> bool { let w = hwnd(window); unsafe { !IsZoomed(w).as_bool() && !IsIconic(w).as_bool() && !IsWindowArranged(w).as_bool() } }

fn scale(window: HWND) -> f64 { unsafe { GetDpiForWindow(window).max(96) as f64 / 96.0 } }

unsafe extern "system" fn procedure(window: HWND, message: u32, w: WPARAM, l: LPARAM, _: usize, bar: usize) -> LRESULT {
    let bar = bar as *const Titlebar;
    let next = || unsafe { DefSubclassProc(window, message, w, l) };
    if message == WM_NCDESTROY { let done = next(); unsafe { drop(Rc::from_raw(bar)); } return done; }
    let me = unsafe { Rc::increment_strong_count(bar); Rc::from_raw(bar) }; // ce qu'il entend peut fermer la fenêtre
    let button = |code: usize| matches!(code as u32, HTMINBUTTON | HTMAXBUTTON | HTCLOSE);
    match message {
        WM_NCCALCSIZE if w.0 != 0 => {
            let size = l.0 as *mut NCCALCSIZE_PARAMS;
            let top = unsafe { (*size).rgrc[0].top };
            let done = next();
            // Agrandie, une fenêtre dépasse de l'écran de l'épaisseur de sa bordure.
            let over = unsafe { if IsZoomed(window).as_bool() { let dpi = GetDpiForWindow(window); GetSystemMetricsForDpi(SM_CYSIZEFRAME, dpi) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi) } else { 0 } };
            unsafe { (*size).rgrc[0].top = top + over; }
            done
        }
        WM_NCHITTEST => match next() { LRESULT(r) if r == HTCLIENT as isize => LRESULT(me.part(window, l) as isize), other => other },
        WM_GETMINMAXINFO => {
            let done = next();
            let (least, scale) = (me.least.get(), scale(window));
            unsafe { (*(l.0 as *mut MINMAXINFO)).ptMinTrackSize = POINT { x: (least.0 * scale).round() as i32, y: (least.1 * scale).round() as i32 }; }
            done
        }
        WM_NCMOUSEMOVE => {
            let over = if button(w.0) { w.0 as u32 } else { 0 };
            if over != 0 { let mut track = TRACKMOUSEEVENT { cbSize: size_of::<TRACKMOUSEEVENT>() as u32, dwFlags: TME_LEAVE | TME_NONCLIENT, hwndTrack: window, dwHoverTime: 0 }; unsafe { let _ = TrackMouseEvent(&mut track); } }
            if me.over.replace(over) != over { me.say(); }
            if over != 0 { LRESULT(0) } else { next() }
        }
        WM_NCMOUSELEAVE => { me.down.set(0); if me.over.replace(0) != 0 { me.say(); } next() }
        WM_NCLBUTTONDOWN | WM_NCLBUTTONDBLCLK if button(w.0) => { me.down.set(w.0 as u32); me.over.set(w.0 as u32); me.say(); LRESULT(0) }
        WM_NCLBUTTONUP if button(w.0) => {
            if me.down.replace(0) == w.0 as u32 {
                let order = match w.0 as u32 { HTMINBUTTON => SC_MINIMIZE, HTCLOSE => SC_CLOSE, _ if unsafe { IsZoomed(window).as_bool() } => SC_RESTORE, _ => SC_MAXIMIZE };
                unsafe { let _ = PostMessageW(Some(window), WM_SYSCOMMAND, WPARAM(order as usize), l); }
            }
            me.say();
            LRESULT(0)
        }
        WM_ENTERSIZEMOVE => { super::guard(|| (me.heard)(Said::Moving(true))); next() }
        WM_EXITSIZEMOVE => { let done = next(); super::guard(|| (me.heard)(Said::Moving(false))); done }
        _ => next(),
    }
}
