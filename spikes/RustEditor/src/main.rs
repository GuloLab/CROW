//! R-2 : une fenêtre Slint peut-elle porter l'éditeur de CROW ? Prototype jetable.
//! `rust-editor [--theme nom] [--size LxH] [--bench | --shots dossier]`
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
mod scene;
use scene::{Item, Kind};
use skia_safe::{Color, Contains, Image, Point};
use slint::{ComponentHandle, Rgba8Pixel, SharedPixelBuffer, SharedString};
use std::{cell::RefCell, io::Write, rc::Rc, time::Instant};

slint::include_modules!();

const COLORS: [Color; 4] = [Color::from_rgb(0xC8, 0x1E, 0x1E), Color::from_rgb(0xFF, 0xB0, 0), Color::from_rgb(0x15, 0x18, 0x1E), Color::from_rgb(0x1E, 0x50, 0xC8)];
const WIDTHS: [f32; 5] = [1.0, 2.0, 4.0, 6.0, 10.0];

struct Editor {
    page: Image,
    items: Vec<Item>,
    undo: Vec<Vec<Item>>,
    redo: Vec<Vec<Item>>,
    chosen: Option<usize>,
    grip: Option<Point>,
    creating: bool,
    color: usize,
    width: usize,
    zoom: f32,
    pan: Point,
    back: Color,
    buffers: Vec<SharedPixelBuffer<Rgba8Pixel>>,
    last: f64, // durée du dernier dessin, en ms
}

impl Editor {
    fn save(&mut self) { self.undo.push(self.items.clone()); self.redo.clear(); }
    fn swap(&mut self, back: bool) -> bool {
        let (from, to) = if back { (&mut self.undo, &mut self.redo) } else { (&mut self.redo, &mut self.undo) };
        let Some(items) = from.pop() else { return false };
        to.push(std::mem::replace(&mut self.items, items));
        self.chosen = None;
        true
    }
    fn describe(&self) -> String {
        let what = self.chosen.and_then(|i| self.items.get(i).map(|x| (i, x)));
        match what {
            Some((i, x)) => format!("{} {} sur {}, à {} ; {}", x.name(), i + 1, self.items.len(), x.bounds().left.round(), x.bounds().top.round()),
            None => format!("{} annotations, aucune choisie", self.items.len()),
        }
    }
}

fn show(ui: &EditorWindow, e: &Rc<RefCell<Editor>>, say: Option<&str>) {
    let mut e = e.borrow_mut();
    let scale = ui.window().scale_factor();
    let (w, h) = ((ui.get_view_width() * scale).round() as u32, (ui.get_view_height() * scale).round() as u32);
    if w == 0 || h == 0 { return; }
    let t = Instant::now();
    let mut buffer = if e.buffers.len() > 2 { e.buffers.remove(0) } else { SharedPixelBuffer::new(w, h) };
    if (buffer.width(), buffer.height()) != (w, h) { buffer = SharedPixelBuffer::new(w, h); }
    scene::render(&mut buffer, &e.page, &e.items, e.chosen, e.zoom * scale, e.pan * scale, e.back);
    ui.set_picture(slint::Image::from_rgba8_premultiplied(buffer.clone()));
    e.buffers.push(buffer);
    e.last = t.elapsed().as_secs_f64() * 1000.0;
    ui.set_zoom(e.zoom * 100.0);
    ui.set_described(e.describe().into());
    if let Some(say) = say { ui.set_message(say.into()); }
}

fn look(name: &str) -> Look {
    let c = |x: u32| slint::Color::from_rgb_u8((x >> 16) as u8, (x >> 8) as u8, x as u8);
    let (ink, amber, plume, white) = (0x15181E, 0xFFB000, 0xF6F7F9, 0xFFFFFF);
    let of = |background, surface, text, accent, on, mark| Look { background: c(background), surface: c(surface), text: c(text), accent: c(accent), on_accent: c(on), mark: c(mark), line: c(text).with_alpha(0.3) };
    match name {
        "plume" => of(plume, white, ink, amber, ink, 0xC76B00),
        "ambre" => of(amber, 0xFFC23D, ink, ink, plume, ink),
        "mono-encre" => of(white, white, ink, ink, white, ink),
        "mono-blanc" => of(ink, 0x23272F, white, white, ink, white),
        "contraste" => { // couleurs que Windows donne à un thème de contraste ; lignes pleines
            let s = |i| { let x = unsafe { GetSysColor(i) }; (x & 0xFF) << 16 | x & 0xFF00 | x >> 16 & 0xFF };
            let fixed = if contrast_on() { [s(5), s(8), s(13), s(14)] } else { [0, white, 0x1AEBFF, 0] }; // hors contraste élevé : valeurs du thème « Contraste noir »
            Look { line: c(fixed[1]), ..of(fixed[0], fixed[0], fixed[1], fixed[2], fixed[3], fixed[2]) }
        }
        _ => of(ink, 0x23272F, plume, amber, ink, amber),
    }
}

#[link(name = "user32")]
unsafe extern "system" {
    fn GetSysColor(index: i32) -> u32;
    fn SystemParametersInfoW(action: u32, size: u32, to: *mut HighContrast, flags: u32) -> i32;
}
#[repr(C)]
struct HighContrast { size: u32, flags: u32, scheme: *mut u16 }
fn contrast_on() -> bool {
    let mut h = HighContrast { size: size_of::<HighContrast>() as u32, flags: 0, scheme: std::ptr::null_mut() };
    unsafe { SystemParametersInfoW(0x42, h.size, &mut h, 0) != 0 && h.flags & 1 != 0 }
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let after = |name: &str| args.iter().position(|a| a == name).and_then(|i| args.get(i + 1)).cloned();
    let started = Instant::now();
    let ui = EditorWindow::new().unwrap();
    let theme = after("--theme").unwrap_or_else(|| if contrast_on() { "contraste" } else { "encre" }.into());
    let l = look(&theme);
    let back = Color::from_rgb(l.surface.red(), l.surface.green(), l.surface.blue());
    ui.global::<Theme>().set_look(l);
    if let Some((w, h)) = after("--size").and_then(|s| s.split_once('x').map(|(w, h)| (w.parse::<u32>().unwrap(), h.parse::<u32>().unwrap()))) {
        ui.window().set_size(slint::PhysicalSize::new(w, h));
    }
    let text = after("--text").unwrap_or("Étape : vérifier ça".into());
    let item = |kind, a, b, color, width| Item { kind, a, b, color: COLORS[color], fill: None, width };
    let e = Rc::new(RefCell::new(Editor {
        page: scene::page(3440, 1440),
        items: vec![item(Kind::Arrow, Point::new(200.0, 400.0), Point::new(520.0, 220.0), 0, 6.0), item(Kind::Box, Point::new(560.0, 120.0), Point::new(860.0, 300.0), 3, 6.0), item(Kind::Text(text.clone()), Point::new(240.0, 60.0), Point::new(540.0, 105.0), 2, 1.0)],
        undo: vec![], redo: vec![], chosen: None, grip: None, creating: false, color: 0, width: 3, zoom: 1.0, pan: Point::default(), back, buffers: vec![], last: 0.0,
    }));
    wire(&ui, &e);
    ui.show().unwrap();
    { // la taille de la vue n'est connue qu'une fois la fenêtre ouverte
        let (ui, e) = (ui.as_weak(), e.clone());
        slint::Timer::single_shot(std::time::Duration::from_millis(50), move || show(&ui.unwrap(), &e, Some("Prêt")));
    }
    if args.iter().any(|a| a == "--bench") { bench(&ui, &e, started); }
    if let Some(folder) = after("--shots") {
        let (ui, e) = (ui.as_weak(), e.clone());
        let save = move |ui: &EditorWindow, name: String| {
            let shot = ui.window().take_snapshot().unwrap();
            let image = skia_safe::images::raster_from_data(&skia_safe::ImageInfo::new((shot.width() as i32, shot.height() as i32), skia_safe::ColorType::RGBA8888, skia_safe::AlphaType::Unpremul, None), skia_safe::Data::new_copy(shot.as_bytes()), shot.width() as usize * 4).unwrap();
            std::fs::write(format!("{folder}/{name}.png"), image.encode(None, skia_safe::EncodedImageFormat::PNG, 100).unwrap().as_bytes()).unwrap();
        };
        slint::Timer::single_shot(std::time::Duration::from_millis(600), move || {
            let u = ui.unwrap();
            save(&u, theme.clone());
            write(&u, &e, Some(2), &text); // la saisie, par-dessus le même texte
            e.borrow_mut().items[2].color = Color::TRANSPARENT;
            show(&u, &e, None);
            slint::Timer::single_shot(std::time::Duration::from_millis(300), move || { save(&ui.unwrap(), format!("{theme}-saisie")); slint::quit_event_loop().unwrap(); });
        });
    }
    slint::run_event_loop().unwrap();
}

fn wire(ui: &EditorWindow, e: &Rc<RefCell<Editor>>) {
    macro_rules! on { ($set:ident, |$u:ident, $e:ident $(, $a:ident)*| $body:block) => {{
        let (weak, $e) = (ui.as_weak(), e.clone());
        ui.$set(move |$($a),*| { let $u = weak.unwrap(); $body });
    }}; }
    on!(on_copy, |u, e| { show(&u, &e, Some("Image copiée")) });
    on!(on_settings, |u, e| { show(&u, &e, Some("Réglages ouverts")) });
    on!(on_pin, |u, e| { show(&u, &e, Some("Image épinglée")) });
    on!(on_picked_tool, |_u, e, _i| { e.borrow_mut().chosen = None; });
    on!(on_picked_color, |u, e, i| {
        { let mut e = e.borrow_mut(); e.color = i as usize; if let Some(c) = e.chosen { e.save(); e.items[c].color = COLORS[i as usize]; } }
        show(&u, &e, None);
    });
    on!(on_picked_width, |u, e, i| {
        { let mut e = e.borrow_mut(); e.width = i as usize; if let Some(c) = e.chosen { e.save(); e.items[c].width = WIDTHS[i as usize]; } }
        show(&u, &e, None);
    });
    on!(on_set_opacity, |u, e, v| {
        { let mut e = e.borrow_mut(); if let Some(c) = e.chosen { let x = &mut e.items[c]; x.color = x.color.with_a((v * 2.55) as u8); } }
        show(&u, &e, None);
    });
    on!(on_set_zoom, |u, e, v| { e.borrow_mut().zoom = (v / 100.0).clamp(0.1, 4.0); show(&u, &e, None) });
    on!(on_set_size, |u, e, t| { show(&u, &e, Some(&format!("Largeur demandée : {t}"))) });
    on!(on_pressed, |u, e, x, y| {
        let mut writing = false;
        {
            let mut e = e.borrow_mut();
            let at = (Point::new(x, y) - e.pan) * (1.0 / e.zoom);
            e.grip = Some(at);
            match u.get_tool() {
                0 => { e.chosen = e.items.iter().rposition(|i| i.bounds().with_outset((8.0, 8.0)).contains(skia_safe::Rect::from_xywh(at.x, at.y, 0.1, 0.1))); if e.chosen.is_some() { e.save(); } }
                5 => writing = true,
                n => {
                    e.save();
                    let kind = [Kind::Arrow, Kind::Box, Kind::Ellipse, Kind::Line][n as usize - 1].clone();
                    let (color, width) = (COLORS[e.color], WIDTHS[e.width]);
                    e.items.push(Item { kind, a: at, b: at, color, fill: None, width });
                    (e.chosen, e.creating) = (Some(e.items.len() - 1), true);
                }
            }
        }
        if writing { write(&u, &e, None, ""); } else { show(&u, &e, None); }
    });
    on!(on_dragged, |u, e, x, y| {
        {
            let mut e = e.borrow_mut();
            let at = (Point::new(x, y) - e.pan) * (1.0 / e.zoom);
            let (Some(from), Some(c)) = (e.grip, e.chosen) else { return };
            if e.creating { e.items[c].b = at; } else { let d = at - from; e.items[c].a += d; e.items[c].b += d; e.grip = Some(at); }
        }
        show(&u, &e, None);
    });
    on!(on_released, |_u, e| { let mut e = e.borrow_mut(); (e.grip, e.creating) = (None, false); });
    on!(on_written, |u, e, text| {
        let text: SharedString = text;
        {
            let mut e = e.borrow_mut();
            e.save();
            let (color, at) = (COLORS[e.color], e.grip.unwrap_or(Point::new(300.0, 500.0)));
            match e.chosen { // un texte repris garde sa place
                Some(c) if matches!(e.items[c].kind, Kind::Text(_)) => e.items[c].kind = Kind::Text(text.to_string()),
                _ if !text.is_empty() => { e.items.push(Item { kind: Kind::Text(text.to_string()), a: at, b: at + Point::new(300.0, 45.0), color, fill: None, width: 1.0 }); e.chosen = Some(e.items.len() - 1); }
                _ => {}
            }
        }
        show(&u, &e, Some(&format!("Texte posé : {text}")));
    });
    on!(on_key, |u, e, text, ctrl, shift, _repeat| { key(&u, &e, &text, ctrl, shift) });
}

/// Ouvre la saisie sur l'image, à la place du texte choisi.
fn write(ui: &EditorWindow, e: &Rc<RefCell<Editor>>, item: Option<usize>, text: &str) {
    let (at, zoom, color) = {
        let e = e.borrow();
        (item.map_or(e.grip.unwrap_or(Point::new(300.0, 500.0)), |i| e.items[i].a) * e.zoom + e.pan, e.zoom, item.map_or(COLORS[e.color], |i| e.items[i].color))
    };
    ui.set_note_x(at.x); ui.set_note_y(at.y); ui.set_note_size(32.0 * zoom);
    ui.set_note_color(slint::Color::from_rgb_u8(color.r(), color.g(), color.b()));
    ui.invoke_write(text.into());
}

/// Tout ce que l'éditeur fait au clavier quand l'image a le focus.
fn key(ui: &EditorWindow, e: &Rc<RefCell<Editor>>, text: &str, ctrl: bool, shift: bool) -> bool {
    use slint::platform::Key;
    let is = |k: Key| text == SharedString::from(k).as_str();
    let arrow = [(Key::LeftArrow, (-1.0, 0.0)), (Key::RightArrow, (1.0, 0.0)), (Key::UpArrow, (0.0, -1.0)), (Key::DownArrow, (0.0, 1.0))].into_iter().find(|(k, _)| is(k.clone())).map(|(_, d)| Point::from(d));
    let mut say = None;
    {
        let mut b = e.borrow_mut();
        let b = &mut *b;
        if let Some(d) = arrow {
            let d = d * if ctrl { 1.0 } else { 10.0 };
            let Some(c) = b.chosen else { b.pan -= d * 4.0; drop(say); show_later(ui, e); return true };
            b.save();
            if shift { b.items[c].b += d; } else { b.items[c].a += d; b.items[c].b += d; }
            say = Some(b.describe());
        } else if is(Key::PageDown) || is(Key::PageUp) { // annotation suivante ou précédente
            let n = b.items.len();
            if n == 0 { return true; }
            b.chosen = Some(match (b.chosen, is(Key::PageDown)) { (None, true) => 0, (None, false) => n - 1, (Some(c), true) => (c + 1) % n, (Some(c), false) => (c + n - 1) % n });
            say = Some(b.describe());
        } else if is(Key::Delete) {
            let Some(c) = b.chosen.take() else { return false };
            b.save();
            say = Some(format!("{} supprimée", b.items.remove(c).name()));
        } else if is(Key::Escape) {
            if b.chosen.take().is_none() { return false; }
        } else if ctrl && (text == "z" || text == "y") {
            say = Some(if b.swap(text == "z") { b.describe() } else { "Rien à annuler".into() });
        } else if ctrl && text == "0" { (b.zoom, b.pan) = (1.0, Point::default());
        } else if ctrl && (text == "+" || text == "-") { b.zoom = (b.zoom + if text == "+" { 0.1 } else { -0.1 }).clamp(0.1, 4.0);
        } else if is(Key::Return) { // modifier le texte choisi, ou poser l'annotation de l'outil
            if let Some(c) = b.chosen && let Kind::Text(t) = &b.items[c].kind {
                let t = t.clone();
                let (ui, e) = (ui.as_weak(), e.clone());
                slint::Timer::single_shot(Default::default(), move || write(&ui.unwrap(), &e, Some(c), &t));
                return true;
            }
            match ui.get_tool() {
                0 => return false,
                5 => { b.chosen = None; let (ui, e) = (ui.as_weak(), e.clone()); slint::Timer::single_shot(Default::default(), move || write(&ui.unwrap(), &e, None, "")); return true; }
                n => {
                    b.save();
                    let kind = [Kind::Arrow, Kind::Box, Kind::Ellipse, Kind::Line][n as usize - 1].clone();
                    b.items.push(Item { kind, a: Point::new(300.0, 300.0), b: Point::new(600.0, 480.0), color: COLORS[b.color], fill: None, width: WIDTHS[b.width] });
                    b.chosen = Some(b.items.len() - 1);
                    say = Some(b.describe());
                }
            }
        } else { return false; }
    }
    show(ui, e, say.as_deref());
    true
}

fn show_later(ui: &EditorWindow, e: &Rc<RefCell<Editor>>) {
    let (ui, e) = (ui.as_weak(), e.clone());
    slint::Timer::single_shot(Default::default(), move || show(&ui.unwrap(), &e, None));
}

/// Du changement à la fin du rendu de la fenêtre, comme l'essai de vitesse du C#.
fn bench(ui: &EditorWindow, e: &Rc<RefCell<Editor>>, started: Instant) {
    struct Run { case: usize, step: usize, from: Instant, whole: Vec<f64>, drawn: Vec<f64>, waiting: bool }
    const STEPS: usize = 120;
    let names = ["déplacement à 100 %", "déplacement à 50 %", "déplacement à 75 %", "déplacement à 300 %", "zoom continu", "forme modifiée à chaque image", "tracé de 5 000 points"];
    let mut seed = 1u32;
    let mut random = move |n: i32| { seed = seed.wrapping_mul(1664525).wrapping_add(1013904223); ((seed >> 8) as i32 % n) as f32 };
    let styles = [(Color::from_rgb(0xFF, 0xB0, 0), 6.0, None), (Color::BLACK, 1.0, None), (Color::from_argb(0x80, 0xFF, 0xFF, 0), 10.0, None), (Color::from_rgb(0, 0, 0x80), 4.0, Some(Color::from_argb(0x60, 0, 0xC0, 0xFF)))];
    let scene: Vec<Item> = (0..100).map(|i| {
        let (color, width, fill) = styles[i / 4 % 4];
        let kind = [Kind::Arrow, Kind::Box, Kind::Ellipse, Kind::Line][i % 4].clone();
        Item { kind, a: Point::new(random(3440), random(1440)), b: Point::new(random(3440), random(1440)), color, fill, width }
    }).collect();
    e.borrow_mut().items = scene;
    let out = Rc::new(RefCell::new(std::fs::File::create(std::env::temp_dir().join("rust-editor-bench.txt")).unwrap()));
    writeln!(out.borrow_mut(), "fenêtre prête en {:.0} ms", started.elapsed().as_secs_f64() * 1000.0).unwrap();
    let run = Rc::new(RefCell::new(Run { case: 0, step: 0, from: Instant::now(), whole: vec![], drawn: vec![], waiting: false }));
    let (weak, e) = (ui.as_weak(), e.clone());
    let next: Rc<dyn Fn()> = {
        let (run, weak) = (run.clone(), weak.clone());
        Rc::new(move || {
            let ui = weak.unwrap();
            let (case, step) = { let mut r = run.borrow_mut(); r.from = Instant::now(); r.waiting = true; (r.case, r.step) };
            {
                let mut b = e.borrow_mut();
                match case {
                    0..4 => {
                        b.zoom = [1.0, 0.5, 0.75, 3.0][case];
                        b.pan += if step % 40 < 20 { Point::new(-9.0, 3.0) } else { Point::new(9.0, -3.0) };
                    }
                    4 => b.zoom = 0.5 + (step % 50) as f32 / 50.0,
                    5 => { (b.zoom, b.pan) = (0.9, Point::default()); b.items[50] = Item { kind: Kind::Ellipse, a: Point::new(100.0, 100.0), b: Point::new(500.0 + step as f32 * 5.0, 900.0), color: styles[3].0, fill: styles[3].2, width: 4.0 }; }
                    _ => {
                        let at = |i: usize| Point::new(1700.0 + 1500.0 * (i as f32 * 0.0033).sin(), 700.0 + 600.0 * (i as f32 * 0.0071).sin());
                        b.items = vec![Item { kind: Kind::Stroke((0..5000 + step * 10).map(at).collect()), a: Point::default(), b: Point::new(3440.0, 1440.0), color: styles[0].0, fill: None, width: 6.0 }];
                    }
                }
            }
            show(&ui, &e, None);
            run.borrow_mut().drawn.push(e.borrow().last);
            ui.window().request_redraw();
        })
    };
    let first = next.clone();
    slint::Timer::single_shot(std::time::Duration::from_millis(800), move || first());
    let size = ui.as_weak();
    ui.window().set_rendering_notifier(move |state, _| {
        if !matches!(state, slint::RenderingState::AfterRendering) { return; }
        let mut r = run.borrow_mut();
        if !r.waiting { return; }
        r.waiting = false;
        let t = r.from.elapsed().as_secs_f64() * 1000.0;
        r.whole.push(t);
        r.step += 1;
        if r.step == STEPS {
            let p = |v: &[f64], q: f64| { let mut v = v[5..].to_vec(); v.sort_by(f64::total_cmp); v[((v.len() as f64 * q) as usize).min(v.len() - 1)] };
            let s = size.unwrap();
            writeln!(out.borrow_mut(), "{:<32} vue {}x{} : p50 {:5.1} ms, p95 {:5.1} ms, max {:5.1} ms (dont dessin p95 {:.1})", names[r.case], s.get_view_width(), s.get_view_height(), p(&r.whole, 0.5), p(&r.whole, 0.95), p(&r.whole, 1.0), p(&r.drawn, 0.95)).unwrap();
            (r.case, r.step) = (r.case + 1, 0);
            (r.whole, r.drawn) = (vec![], vec![]);
            if r.case == names.len() { slint::quit_event_loop().unwrap(); return; }
        }
        let next = next.clone();
        slint::Timer::single_shot(Default::default(), move || next());
    }).unwrap();
}
