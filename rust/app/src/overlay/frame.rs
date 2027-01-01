//! Cadre de la zone filmée, absent de la vidéo. Quatre bandes plutôt qu'une grande fenêtre transparente : rien ne couvre la zone, et les clics passent au travers.
use super::paint;
use crate::{ui::{self, Pane, PaneStyle}, windows::{is_wayland, screens, surface::{self, Dib}}};
use crow_core::{PixelRect, Rect, selection::{AMBER, INK, RED}, strings};
use std::{cell::{Cell, RefCell}, rc::Rc};

pub struct Frame { sides: RefCell<Vec<(Pane, PixelRect)>>, filming: Cell<bool>, gone: Cell<bool> }

impl Frame {
    pub fn show(zone: PixelRect) -> Rc<Frame> {
        let all = screens::all();
        let scale = all.iter().filter(|d| !d.bounds.intersect(zone).is_empty()).map(|d| d.scale).fold(1.0, f64::max);
        let places = sides(zone, &all.iter().map(|d| d.bounds).collect::<Vec<_>>(), crow_core::geom::round(4.0 * scale) as i32);
        let places = places.into_iter().filter(move |r| cfg!(windows) || !is_wayland() && r.intersect(zone).is_empty()); // X11 ne sait pas retirer une bande de ce qu'il filme, et Wayland ne dit pas où la poser
        let frame = Rc::new(Frame { sides: RefCell::default(), filming: Cell::new(false), gone: Cell::new(false) });
        let me = frame.clone();
        ui::spawn(async move {
            for r in places {
                let Some(pane) = Pane::new(PaneStyle { title: strings::RECORDING_TITLE, layered: true, hidden_from_captures: true, ..Default::default() }, |_| {}).await else { continue };
                if me.gone.get() { return; }
                surface::pass(pane.handle, true);
                me.sides.borrow_mut().push((pane, r));
            }
            me.draw();
            for (p, r) in me.sides.borrow().iter() { surface::place(p.handle, *r, true); surface::pass(p.handle, true); }
        });
        frame
    }
    /// Rouge pendant que l'on filme ; ambre avant le départ et en pause.
    pub fn paint(&self, filming: bool) { if self.filming.replace(filming) != filming { self.draw(); } }
    fn draw(&self) {
        for (p, r) in self.sides.borrow().iter() {
            let Some(mut dib) = Dib::new(r.width, r.height) else { continue };
            // Bord d'encre, cœur de couleur : visible sur tout fond.
            paint::on(&mut dib, false, |c| {
                c.draw_rect(paint::sk(Rect::new(0.0, 0.0, r.width as f64, r.height as f64)), &paint::ink(INK));
                c.draw_rect(paint::sk(heart(*r)), &paint::ink(if self.filming.get() { RED } else { AMBER }));
            });
            dib.show_layered(p.handle, (r.x, r.y), 255);
        }
    }
    pub fn hide(&self) { self.gone.set(true); self.sides.borrow_mut().clear(); }
}
impl Drop for Frame { fn drop(&mut self) { self.hide(); } }

/// Partie colorée d'une bande, sans son bord ; rien, quand la zone ne fait qu'un ou deux pixels.
fn heart(side: PixelRect) -> Rect { Rect::new(1.0, 1.0, (side.width - 2).max(0) as f64, (side.height - 2).max(0) as f64) }

/// Haut, bas, gauche, droite. Autour de la zone ; à l'intérieur là où elle touche le bord de son écran, car dehors il n'y a rien, ou un autre écran.
fn sides(z: PixelRect, displays: &[PixelRect], thick: i32) -> [PixelRect; 4] {
    let out = |x, y, w, h| if displays.iter().any(|d| !d.intersect(z).is_empty() && !d.intersect(PixelRect::new(x, y, w, h)).is_empty()) { thick } else { 0 };
    let o = PixelRect::from_edges(z.x - out(z.x - thick, z.y, thick, z.height), z.y - out(z.x, z.y - thick, z.width, thick), z.right() + out(z.right(), z.y, thick, z.height), z.bottom() + out(z.x, z.bottom(), z.width, thick));
    let tall = (o.height - 2 * thick).max(1);
    [PixelRect::new(o.x, o.y, o.width, thick), PixelRect::new(o.x, o.bottom() - thick, o.width, thick), PixelRect::new(o.x, o.y + thick, thick, tall), PixelRect::new(o.right() - thick, o.y + thick, thick, tall)]
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_frame_surrounds_the_zone_without_leaving_its_screen() {
        let screens = [PixelRect::new(0, 0, 1000, 800), PixelRect::new(1000, 0, 1000, 800)];
        let inside = PixelRect::new(100, 100, 300, 200);
        for s in sides(inside, &screens, 4) { assert!(s.intersect(inside).is_empty(), "{s:?}"); }
        for s in sides(screens[0], &screens, 4) { assert_eq!(s.intersect(screens[0]), s, "zone plein écran : rien ne déborde sur l'autre écran"); }
    }

    #[test]
    fn a_zone_one_pixel_high_has_a_frame_too() {
        for zone in [PixelRect::new(100, 100, 8, 1), PixelRect::new(0, 0, 1, 8)] { for s in sides(zone, &[PixelRect::new(0, 0, 1000, 800)], 4) { assert!(heart(s).width >= 0.0 && heart(s).height >= 0.0, "{s:?}"); } }
    }
}
