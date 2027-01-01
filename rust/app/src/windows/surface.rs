//! Image partagée avec Windows, et son affichage dans une fenêtre que CROW dessine lui-même.
use super::{hwnd, set_dwm};
use crow_core::PixelRect;
use slint::winit_030::winit::{platform::windows::{CornerPreference, WindowAttributesExtWindows}, window::WindowAttributes};
use windows::{Win32::{Foundation::*, Graphics::{Dwm::*, Gdi::*}, UI::WindowsAndMessaging::*}, core::BOOL};

pub struct Dib { pub dc: HDC, bitmap: HBITMAP, old: HGDIOBJ, bits: *mut u32, pub width: i32, pub height: i32 }

impl Dib {
    pub fn new(width: i32, height: i32) -> Option<Dib> {
        if width <= 0 || height <= 0 { return None; }
        let info = BITMAPINFO { bmiHeader: BITMAPINFOHEADER { biSize: size_of::<BITMAPINFOHEADER>() as u32, biWidth: width, biHeight: -height, biPlanes: 1, biBitCount: 32, ..Default::default() }, ..Default::default() };
        unsafe {
            let dc = CreateCompatibleDC(None);
            let mut bits = std::ptr::null_mut();
            let Ok(bitmap) = CreateDIBSection(Some(dc), &info, DIB_RGB_COLORS, &mut bits, None, 0) else { let _ = DeleteDC(dc); return None };
            let old = SelectObject(dc, bitmap.into());
            Some(Dib { dc, bitmap, old, bits: bits.cast(), width, height })
        }
    }
    pub fn pixels(&mut self) -> &mut [u32] { unsafe { let _ = GdiFlush(); std::slice::from_raw_parts_mut(self.bits, self.width as usize * self.height as usize) } }
    pub fn bytes(&mut self) -> &mut [u8] { let p = self.pixels(); unsafe { std::slice::from_raw_parts_mut(p.as_mut_ptr().cast(), p.len() * 4) } }

    /// Recopie une partie dans une fenêtre opaque.
    pub fn show(&self, window: isize, part: PixelRect) {
        unsafe {
            let dc = GetDC(Some(hwnd(window)));
            let _ = BitBlt(dc, part.x, part.y, part.width, part.height, Some(self.dc), part.x, part.y, SRCCOPY);
            let _ = GdiFlush();
            ReleaseDC(Some(hwnd(window)), dc);
        }
    }
    /// Devient toute la fenêtre, sa transparence comprise. Un pixel entièrement transparent laisse passer les clics.
    pub fn show_layered(&self, window: isize, at: (i32, i32), opacity: u8) {
        let (to, size, from) = (POINT { x: at.0, y: at.1 }, SIZE { cx: self.width, cy: self.height }, POINT::default());
        let blend = BLENDFUNCTION { BlendOp: AC_SRC_OVER as u8, BlendFlags: 0, SourceConstantAlpha: opacity, AlphaFormat: AC_SRC_ALPHA as u8 };
        unsafe { let _ = UpdateLayeredWindow(hwnd(window), None, Some(&to), Some(&size), Some(self.dc), Some(&from), COLORREF(0), Some(&blend), ULW_ALPHA); }
    }
    /// Après [`Dib::show_layered`] : ne recopie que la partie redessinée. Un écran entier coûterait plusieurs millisecondes à chaque mouvement.
    pub fn show_part(&self, window: isize, part: PixelRect) {
        let (size, from, dirty) = (SIZE { cx: self.width, cy: self.height }, POINT::default(), RECT { left: part.x, top: part.y, right: part.right(), bottom: part.bottom() });
        let blend = BLENDFUNCTION { BlendOp: AC_SRC_OVER as u8, BlendFlags: 0, SourceConstantAlpha: 255, AlphaFormat: AC_SRC_ALPHA as u8 };
        let all = UPDATELAYEREDWINDOWINFO { cbSize: size_of::<UPDATELAYEREDWINDOWINFO>() as u32, psize: &size, hdcSrc: self.dc, pptSrc: &from, pblend: &blend, dwFlags: ULW_ALPHA, prcDirty: &dirty, ..Default::default() };
        unsafe { let _ = GdiFlush(); let _ = UpdateLayeredWindowIndirect(hwnd(window), &all); }
    }
}

impl Drop for Dib {
    fn drop(&mut self) { unsafe { SelectObject(self.dc, self.old); let _ = DeleteObject(self.bitmap.into()); let _ = DeleteDC(self.dc); } }
}

/// Attributs d'une barre ou d'un menu, d'une fenêtre gardée au-dessus, et d'une fenêtre que CROW dessine.
pub fn floating(a: WindowAttributes) -> WindowAttributes { on_top(a).with_undecorated_shadow(true).with_corner_preference(CornerPreference::Round) }
pub fn on_top(a: WindowAttributes) -> WindowAttributes { a.with_skip_taskbar(true) }
pub fn bare(a: WindowAttributes, _layered: bool, _keys: bool) -> WindowAttributes { on_top(a).with_undecorated_shadow(false) }
/// Pixels de l'image par pixel des fenêtres : Windows compte les deux de la même façon.
pub const fn ratio() -> f64 { 1.0 }

/// Retirée de l'écran sans rien changer à son état : pas d'animation.
pub fn cloak(window: isize, on: bool) { set_dwm(window, DWMWA_CLOAK, BOOL::from(on)); }
pub fn still(window: isize) { set_dwm(window, DWMWA_TRANSITIONS_FORCEDISABLED, BOOL::from(true)); }
pub fn round_corners(window: isize) { set_dwm(window, DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND); }

/// Posée au-dessus de tout, sans prendre le clavier.
pub fn place(window: isize, r: PixelRect, show: bool) {
    unsafe { let _ = SetWindowPos(hwnd(window), Some(HWND_TOPMOST), r.x, r.y, r.width, r.height, SWP_NOACTIVATE | if show { SWP_SHOWWINDOW } else { SET_WINDOW_POS_FLAGS(0) }); }
}
/// Déplacée sans changer de taille ni de rang.
pub fn move_to(window: isize, at: (i32, i32)) { unsafe { let _ = SetWindowPos(hwnd(window), None, at.0, at.1, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE); } }
/// Repasse au-dessus de tout, à sa place.
pub fn raise(window: isize) { unsafe { let _ = SetWindowPos(hwnd(window), Some(HWND_TOPMOST), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); } }
/// Mode d'emploi lu par les lecteurs d'écran, pour une fenêtre que CROW dessine lui-même.
pub fn describe(window: isize, help: &str) {
    use windows::Win32::{System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance}, UI::Accessibility::{CAccPropServices, HelpText_Property_GUID, IAccPropServices, PROPID_ACC_HELP}};
    let Ok(s) = (unsafe { CoCreateInstance::<_, IAccPropServices>(&CAccPropServices, None, CLSCTX_INPROC_SERVER) }) else { return };
    for what in [PROPID_ACC_HELP, HelpText_Property_GUID] { let _ = unsafe { s.SetHwndPropStr(hwnd(window), OBJID_CLIENT.0 as u32, CHILDID_SELF, what, &windows::core::HSTRING::from(help)) }; }
}
/// Au milieu de cette place, sans changer sa taille.
pub fn center(window: isize, r: PixelRect) {
    if let Some(b) = super::snapshot::bounds(window) { unsafe { let _ = SetWindowPos(hwnd(window), None, r.x + (r.width - b.width) / 2, (r.y + (r.height - b.height) / 2).max(r.y), 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE); } }
}
pub fn frame(window: isize) -> Option<PixelRect> { super::snapshot::bounds(window) }
/// Le geste en cours déplace cette fenêtre, comme par sa barre de titre.
pub fn drag(window: isize) {
    use windows::Win32::UI::Input::KeyboardAndMouse::ReleaseCapture;
    unsafe { let _ = ReleaseCapture(); let _ = PostMessageW(Some(hwnd(window)), WM_NCLBUTTONDOWN, WPARAM(HTCAPTION as usize), LPARAM(0)); }
}
/// Fenêtre affichée, et non retirée de l'écran.
pub fn is_shown(window: isize) -> bool { unsafe { IsWindowVisible(hwnd(window)).as_bool() } }
pub fn hide(window: isize) { unsafe { let _ = ShowWindow(hwnd(window), SW_HIDE); } }

/// Absente des captures et des vidéos.
pub fn exclude(window: isize, on: bool) { unsafe { let _ = SetWindowDisplayAffinity(hwnd(window), if on { WDA_EXCLUDEFROMCAPTURE } else { WDA_NONE }); } }
/// Vrai aussi d'un essai automatique : ses fenêtres restent dans les images, pour être regardées.
pub fn is_excluded(window: isize) -> bool { crate::names::TEST.is_some() || super::snapshot::affinity(hwnd(window)) == WDA_EXCLUDEFROMCAPTURE.0 }
/// Propre à Linux, qui ne sait pas retirer une barre de ce qu'il filme.
pub const fn is_filmed(_place: PixelRect) -> bool { false }

/// Une fenêtre transparente laisse voir ce qu'elle couvre ; pas sur tous les bureaux de Linux.
pub const fn sees_through() -> bool { true }

/// Styles en plus de ceux de winit, qui les oublie à chaque changement d'état : à reposer après un affichage.
pub fn add_style(window: isize, style: WINDOW_EX_STYLE, on: bool) {
    let now = super::snapshot::ex_style(window);
    let next = if on { now | style } else { now & !style };
    if next != now { unsafe { SetWindowLongW(hwnd(window), GWL_EXSTYLE, next.0 as i32); } }
}
/// winit garde à ses fenêtres sans bordure le style d'une barre de titre, que Windows peut dessiner par-dessus une image transparente quand elle perd le clavier.
pub fn layered(window: isize) {
    unsafe { let now = GetWindowLongW(hwnd(window), GWL_STYLE); SetWindowLongW(hwnd(window), GWL_STYLE, now & !(WS_CAPTION | WS_SYSMENU | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX).0 as i32); }
    add_style(window, WS_EX_LAYERED, true);
}
/// Les clics traversent la fenêtre, ou lui reviennent.
pub fn pass(window: isize, through: bool) { if through { layered(window); } add_style(window, WS_EX_TRANSPARENT, through); }
