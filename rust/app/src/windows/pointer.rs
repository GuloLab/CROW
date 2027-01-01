//! Pointeur de la souris à un instant : sa place à l'écran et son dessin, réduit à ce qui se voit.
use super::surface::Dib;
use crate::frozen::Desktop;
use crow_core::{Bitmap, PixelRect};
use std::{cell::Cell, time::Duration};
use windows::{Win32::{Foundation::*, Graphics::Gdi::*, UI::{Input::KeyboardAndMouse::*, Shell::{DefSubclassProc, SetWindowSubclass}, WindowsAndMessaging::*}}, core::PCWSTR};

/// `inverts` : pixels qui inversent ce qu'ils couvrent, comme le trait de saisie d'un texte. Couleurs prémultipliées.
pub struct Shot { pub place: PixelRect, pixels: Vec<u32>, inverts: Vec<bool> }

impl Shot {
    /// `None` si aucun pointeur n'est visible : jeu, vidéo, écran tactile.
    pub fn take() -> Option<Shot> {
        let mut now = CURSORINFO { cbSize: size_of::<CURSORINFO>() as u32, ..Default::default() };
        unsafe { GetCursorInfo(&mut now).ok()?; }
        (now.flags == CURSOR_SHOWING).then(|| Shot::read(now.hCursor, (now.ptScreenPos.x, now.ptScreenPos.y)))?
    }

    /// `at` : point visé par ce pointeur.
    pub fn read(cursor: HCURSOR, at: (i32, i32)) -> Option<Shot> {
        let mut info = ICONINFO::default();
        let mut size = BITMAP::default();
        let (width, height) = unsafe {
            GetIconInfo(cursor.into(), &mut info).ok()?; // détruit par son application entre-temps
            let sized = GetObjectW(info.hbmMask.into(), size_of::<BITMAP>() as i32, Some(&raw mut size as _)) != 0;
            let _ = DeleteObject(info.hbmMask.into());
            let plain = info.hbmColor.is_invalid(); // en noir et blanc, deux masques l'un sous l'autre
            if !plain { let _ = DeleteObject(info.hbmColor.into()); }
            if !sized { return None; }
            (size.bmWidth, if plain { size.bmHeight / 2 } else { size.bmHeight })
        };
        // Dessiné par Windows sur du noir puis sur du blanc : l'écart entre les deux donne la transparence, quel que soit le type de pointeur.
        let (black, white) = (draw(cursor, width, height, 0)?, draw(cursor, width, height, 0xFFFFFF)?);
        let (mut pixels, mut inverts, mut seen) = (vec![0u32; black.len()], vec![false; black.len()], PixelRect::default());
        for i in 0..black.len() {
            let (b, w) = (black[i] & 0xFFFFFF, white[i] & 0xFFFFFF);
            let (dark, light) = ((b >> 8 & 255) as i32, (w >> 8 & 255) as i32);
            let alpha = (255 - light + dark).clamp(0, 255) as u32;
            inverts[i] = light < dark;
            if inverts[i] { pixels[i] = b; } else if alpha > 0 { pixels[i] = alpha << 24 | (b >> 16).min(alpha) << 16 | (b >> 8 & 255).min(alpha) << 8 | (b & 255).min(alpha); }
            if pixels[i] != 0 { seen = seen.union(PixelRect::new(i as i32 % width, i as i32 / width, 1, 1)); }
        }
        if seen.is_empty() { return None; }
        fn trim<T: Copy>(all: &[T], seen: PixelRect, width: i32) -> Vec<T> { (seen.y..seen.bottom()).flat_map(|y| all[(y * width + seen.x) as usize..][..seen.width as usize].iter().copied()).collect() }
        let place = PixelRect { x: at.0 - info.xHotspot as i32 + seen.x, y: at.1 - info.yHotspot as i32 + seen.y, ..seen };
        Some(Shot { place, pixels: trim(&pixels, seen, width), inverts: trim(&inverts, seen, width) })
    }

    /// Image du pointeur ; ses pixels inversés sont calculés d'après ce qu'ils couvrent ici.
    pub fn over(&self, desktop: &Desktop) -> Bitmap {
        let out: Vec<u32> = self.pixels.iter().enumerate().map(|(i, p)| {
            if self.inverts[i] {
                let (x, y) = (self.place.x + i as i32 % self.place.width, self.place.y + i as i32 / self.place.width);
                return desktop.pixel(x, y).map_or(0, |under| 0xFF000000 | (under ^ p) & 0xFFFFFF);
            }
            let a = p >> 24; // une image de CROW n'a pas ses couleurs multipliées
            let c = |v: u32| ((v & 255) * 255 + a / 2).checked_div(a).unwrap_or(0);
            a << 24 | c(p >> 16) << 16 | c(p >> 8) << 8 | c(*p)
        }).collect();
        Bitmap::from_pixels(&out, self.place.width)
    }
}

/// Délai d'un double-clic, réglé dans Windows.
pub fn double_click() -> Duration { Duration::from_millis(unsafe { GetDoubleClickTime() } as u64) }

/// Points parcourus depuis l'appel précédent, du plus ancien au plus récent, vus de la place actuelle de la souris : Windows en regroupe plusieurs en un message quand le geste est rapide.
/// À appeler pendant le traitement d'un message de la souris.
pub fn passed() -> Vec<(i32, i32)> {
    thread_local!(static LAST: Cell<(i32, i32, u32)> = const { Cell::new((0, 0, 0)) });
    let here = vec![(0, 0)];
    if crate::names::TEST.is_some() { return here; }
    let (at, time) = unsafe { (GetMessagePos(), GetMessageTime() as u32) };
    let now = MOUSEMOVEPOINT { x: (at & 0xFFFF) as i32, y: (at >> 16) as i32, time, dwExtraInfo: 0 };
    let mut all = [MOUSEMOVEPOINT::default(); 64];
    let count = unsafe { GetMouseMovePointsEx(size_of::<MOUSEMOVEPOINT>() as u32, &now, &mut all, GMMP_USE_DISPLAY_POINTS) };
    let side = |v: i32| (v as u16 as i16) as i32; // un écran à gauche du principal a des coordonnées négatives
    let (x, y) = (side(now.x), side(now.y));
    let last = LAST.replace((x, y, time));
    let found = all.iter().take(count.max(0) as usize).map(|p| (side(p.x), side(p.y), p.time)); // du plus récent au plus ancien
    let mut trail: Vec<_> = found.take_while(|p| *p != last && p.2.wrapping_sub(last.2) < 1000).map(|p| (p.0 - x, p.1 - y)).collect();
    trail.reverse();
    if trail.last() == Some(&(0, 0)) { trail } else { here }
}

/// Pointeurs de Windows.
pub const MOVE: PCWSTR = IDC_SIZEALL;
pub const PEN: PCWSTR = PCWSTR(32631 as _); // IDC_PEN, absent de la crate
pub const CROSS: PCWSTR = IDC_CROSS;
/// Pointeur montré au-dessus d'une fenêtre que CROW dessine lui-même.
pub fn shape(window: isize, pointer: PCWSTR) {
    unsafe extern "system" fn procedure(window: HWND, message: u32, w: WPARAM, l: LPARAM, _: usize, pointer: usize) -> LRESULT {
        if message == WM_SETCURSOR && l.0 as u32 & 0xFFFF == HTCLIENT && let Ok(c) = unsafe { LoadCursorW(None, PCWSTR(pointer as _)) } { unsafe { SetCursor(Some(c)); } return LRESULT(1); }
        unsafe { DefSubclassProc(window, message, w, l) }
    }
    unsafe { let _ = SetWindowSubclass(super::hwnd(window), Some(procedure), 3, pointer.0 as usize); }
}

/// Croix du sélecteur, à l'échelle de l'écran principal.
pub fn cross() -> Option<HCURSOR> {
    thread_local!(static CROSS: Option<HCURSOR> = {
        let size = unsafe { GetSystemMetrics(SM_CXCURSOR) };
        cursor_from(include_bytes!("../../ui/selector.cur"), size)
    });
    CROSS.with(|c| *c)
}

/// Dessin d'un fichier .cur dont la taille convient le mieux.
fn cursor_from(file: &[u8], size: i32) -> Option<HCURSOR> {
    let long = |at: usize| u32::from_le_bytes([file[at], file[at + 1], file[at + 2], file[at + 3]]) as usize;
    let side = |at: usize| match file[at] { 0 => 256, w => w as i32 };
    let best = (0..u16::from_le_bytes([file[4], file[5]]) as usize).map(|i| 6 + 16 * i).min_by_key(|at| (side(*at) - size).abs())?;
    let data = [&file[best + 4..best + 8], file.get(long(best + 12)..)?.get(..long(best + 8))?].concat(); // Windows veut le point visé devant le dessin
    unsafe { CreateIconFromResourceEx(&data, false, 0x30000, side(best), side(best), LR_DEFAULTCOLOR).ok().map(|i| HCURSOR(i.0)) }
}

#[test]
fn the_cross_of_the_selector_can_be_read() { assert!(cross().is_some()); }

fn draw(cursor: HCURSOR, width: i32, height: i32, back: u32) -> Option<Vec<u32>> {
    let mut dib = Dib::new(width, height)?;
    dib.pixels().fill(back);
    unsafe { DrawIconEx(dib.dc, 0, 0, cursor.into(), width, height, 0, None, DI_NORMAL).ok()?; }
    Some(dib.pixels().to_vec())
}
