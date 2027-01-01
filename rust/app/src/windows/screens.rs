use super::text;
use crate::frozen::Display;
use crow_core::PixelRect;
use std::collections::HashMap;
use windows::{Win32::{Devices::Display::*, Foundation::*, Graphics::Gdi::*, UI::{HiDpi::*, WindowsAndMessaging::GetCursorPos}}, core::BOOL};

/// État actuel des écrans, relu à chaque appel : le blanc SDR change sans que Windows prévienne.
pub fn all() -> Vec<Display> {
    unsafe extern "system" fn each(monitor: HMONITOR, _: HDC, _: *mut RECT, to: LPARAM) -> BOOL {
        unsafe { (*(to.0 as *mut Vec<HMONITOR>)).push(monitor) };
        true.into()
    }
    let mut found: Vec<HMONITOR> = vec![];
    unsafe { let _ = EnumDisplayMonitors(None, None, Some(each), LPARAM(&raw mut found as isize)); }
    let colors = colors();
    found.into_iter().filter_map(|m| {
        let (name, bounds) = info(m)?; // débranché entre-temps
        let (mut dpi, mut y) = (96, 96);
        unsafe { GetDpiForMonitor(m, MDT_EFFECTIVE_DPI, &mut dpi, &mut y).ok()?; }
        Some(Display { handle: m.0 as isize, white: colors.get(&name).copied().flatten(), name, bounds, scale: dpi as f64 / 96.0 })
    }).collect()
}

pub fn mouse() -> (i32, i32) { if crate::names::TEST.is_some() { return super::fake::mouse(); } let mut p = POINT::default(); unsafe { let _ = GetCursorPos(&mut p); } (p.x, p.y) }

/// Écran du pointeur.
pub fn under_pointer() -> Option<Display> {
    let (x, y) = mouse();
    let mut all = all();
    let i = all.iter().position(|d| d.bounds.contains(x, y)).unwrap_or(0);
    (i < all.len()).then(|| all.swap_remove(i))
}

/// Écran où se trouve l'essentiel de cette fenêtre.
pub fn of(window: isize) -> Option<Display> {
    let monitor = unsafe { MonitorFromWindow(super::hwnd(window), MONITOR_DEFAULTTONEAREST) };
    all().into_iter().find(|d| d.handle == monitor.0 as isize)
}

/// Cet écran sans la barre des tâches ; `None` s'il vient d'être débranché.
pub fn work_area(display: &Display) -> Option<PixelRect> {
    let mut info = MONITORINFO { cbSize: size_of::<MONITORINFO>() as u32, ..Default::default() };
    unsafe { GetMonitorInfoW(HMONITOR(display.handle as _), &mut info).as_bool() }.then(|| rect(info.rcWork))
}

/// Faux si l'écran a été débranché, déplacé ou redimensionné depuis sa lecture.
pub fn is_current(d: &Display) -> bool { info(HMONITOR(d.handle as _)).is_some_and(|(_, bounds)| bounds == d.bounds) }

pub fn rect(r: RECT) -> PixelRect { PixelRect::from_edges(r.left, r.top, r.right, r.bottom) }

fn info(monitor: HMONITOR) -> Option<(String, PixelRect)> {
    let mut info = MONITORINFOEXW::default();
    info.monitorInfo.cbSize = size_of::<MONITORINFOEXW>() as u32;
    unsafe { GetMonitorInfoW(monitor, &raw mut info as *mut MONITORINFO).as_bool() }.then(|| (text(&info.szDevice), rect(info.monitorInfo.rcMonitor)))
}

/// DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2, que la crate `windows` ne connaît pas encore ; mode 2 : HDR.
#[repr(C)]
#[derive(Default)]
struct ColorInfo2 { header: DISPLAYCONFIG_DEVICE_INFO_HEADER, value: u32, encoding: i32, bits: u32, mode: i32 }

/// Par nom d'écran, le blanc SDR de ceux qui sont en HDR.
fn colors() -> HashMap<String, Option<f32>> {
    let mut found = HashMap::new();
    unsafe {
        let (mut paths, mut modes, mut np, mut nm);
        loop { // la configuration peut changer entre les deux appels
            (np, nm) = (0, 0);
            if GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &mut np, &mut nm) != ERROR_SUCCESS { return found; }
            (paths, modes) = (vec![DISPLAYCONFIG_PATH_INFO::default(); np as usize], vec![DISPLAYCONFIG_MODE_INFO::default(); nm as usize]);
            match QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &mut np, paths.as_mut_ptr(), &mut nm, modes.as_mut_ptr(), None) { ERROR_SUCCESS => break, ERROR_INSUFFICIENT_BUFFER => {} _ => return found }
        }
        let head = |kind, size: usize, adapter, id| DISPLAYCONFIG_DEVICE_INFO_HEADER { r#type: kind, size: size as u32, adapterId: adapter, id };
        for p in &paths[..np as usize] {
            let mut name = DISPLAYCONFIG_SOURCE_DEVICE_NAME { header: head(DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, size_of::<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(), p.sourceInfo.adapterId, p.sourceInfo.id), ..Default::default() };
            if DisplayConfigGetDeviceInfo(&mut name.header) != 0 { continue; }
            let mut mode = ColorInfo2 { header: head(DISPLAYCONFIG_DEVICE_INFO_TYPE(15), size_of::<ColorInfo2>(), p.targetInfo.adapterId, p.targetInfo.id), ..Default::default() };
            let hdr = DisplayConfigGetDeviceInfo(&mut mode.header) == 0 && mode.mode == 2;
            let mut white = DISPLAYCONFIG_SDR_WHITE_LEVEL { header: head(DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL, size_of::<DISPLAYCONFIG_SDR_WHITE_LEVEL>(), p.targetInfo.adapterId, p.targetInfo.id), ..Default::default() };
            let known = DisplayConfigGetDeviceInfo(&mut white.header) == 0 && white.SDRWhiteLevel > 0;
            found.entry(text(&name.viewGdiDeviceName)).or_insert(hdr.then_some(if known { white.SDRWhiteLevel as f32 / 1000.0 } else { 1.0 }));
        }
    }
    found
}

/// Boutons gauche et droit de la souris : enfoncé, et pressé depuis le relevé précédent.
pub struct Buttons { pub at: (i32, i32), pub buttons: [(bool, bool); 2], pub swapped: bool }
pub fn buttons() -> Buttons {
    if crate::names::TEST.is_some() { let pressed = super::fake::click(); return Buttons { at: mouse(), buttons: [(false, pressed), (false, false)], swapped: false }; }
    use windows::Win32::UI::Input::KeyboardAndMouse::{GetAsyncKeyState, VK_LBUTTON, VK_RBUTTON};
    let down = |k: windows::Win32::UI::Input::KeyboardAndMouse::VIRTUAL_KEY| { let s = unsafe { GetAsyncKeyState(k.0 as i32) }; (s < 0, s & 1 != 0) };
    Buttons { at: mouse(), buttons: [down(VK_LBUTTON), down(VK_RBUTTON)], swapped: unsafe { windows::Win32::UI::WindowsAndMessaging::GetSystemMetrics(windows::Win32::UI::WindowsAndMessaging::SM_SWAPBUTTON) != 0 } }
}
