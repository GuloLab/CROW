//! Élément d'interface sous un point : bouton, image, panneau (CAP-11). Ces fonctions bloquent : à appeler hors du fil d'interface.
use super::{hwnd, screens};
use crate::frozen::WindowInfo;
use crow_core::PixelRect;
use std::time::{Duration, Instant};
use windows::{Win32::{Foundation::POINT, System::Com::*, UI::Accessibility::*}, core::Result};

const LIMIT: Duration = Duration::from_millis(200);
const MAX_NAME: usize = 80; // au-delà, c'est le contenu d'un document et non le nom d'un bouton

fn automation() -> Result<IUIAutomation> {
    unsafe {
        let _ = CoInitializeEx(None, COINIT_MULTITHREADED); // déjà fait sur ce fil : sans suite
        CoCreateInstance(&CUIAutomation, None, CLSCTX_INPROC_SERVER)
    }
}

/// Nom de l'élément à cet endroit.
pub fn name_at(x: i32, y: i32) -> Option<String> {
    unsafe {
        let e = automation().ok()?.ElementFromPoint(POINT { x, y }).ok()?;
        let name = String::from_utf16_lossy(&e.CurrentName().ok()?).split_whitespace().collect::<Vec<_>>().join(" ");
        let kind = e.CurrentControlType().ok()?;
        let length = name.encode_utf16().count();
        (!e.CurrentIsPassword().ok()?.as_bool() && length > 0 && length <= MAX_NAME && kind != UIA_WindowControlTypeId && kind != UIA_PaneControlTypeId).then_some(name)
    }
}

/// Part de la fenêtre visée, car le point montrerait le sélecteur. Rend le plus petit élément trouvé dans le temps imparti ; la fenêtre, à défaut.
pub fn find(window: &WindowInfo, (x, y): (i32, i32)) -> PixelRect {
    let mut best = window.bounds;
    let _ = look(window, x, y, &mut best); // fenêtre fermée ou muette : ce qui est déjà trouvé suffit
    best
}

fn look(window: &WindowInfo, x: i32, y: i32, best: &mut PixelRect) -> Result<()> {
    let start = Instant::now();
    unsafe {
        let automation = automation()?;
        let places = automation.CreateCacheRequest()?;
        places.AddProperty(UIA_BoundingRectanglePropertyId)?;
        places.AddProperty(UIA_IsOffscreenPropertyId)?;
        let all = automation.CreateTrueCondition()?;
        let mut element = Some(automation.ElementFromHandle(hwnd(window.handle))?);
        while let Some(parent) = element.take() && start.elapsed() < LIMIT {
            let children = parent.FindAllBuildCache(TreeScope_Children, &all, &places)?;
            let mut smallest = i64::MAX;
            for i in 0..children.Length()? {
                let child = children.GetElement(i)?;
                let r = screens::rect(child.CachedBoundingRectangle()?);
                if r.is_empty() || child.CachedIsOffscreen()?.as_bool() || !r.contains(x, y) { continue; }
                let place = r.intersect(window.bounds);
                let size = place.width as i64 * place.height as i64;
                if place.is_empty() || size >= smallest { continue; }
                (element, smallest) = (Some(child), size);
                if place.width >= 4 && place.height >= 4 { *best = place; }
            }
        }
    }
    Ok(())
}
