//! R-1 : un sélecteur winit et Skia tient-il sur plusieurs écrans ? Prototype jetable.
//!   rust-selector invisible   images fabriquées, sur un bureau caché (spikes/RustEditor/pilote) : aucun écran n'est pris ni couvert
//!   rust-selector reel        fige et couvre les vrais écrans 50 fois, puis une minute de repos : demander avant
mod screens;
use screens::{Capturer, Screen};
use skia_safe::{AlphaType, Color, ColorType, Font, FontMgr, FontStyle, ImageInfo, Paint, PaintStyle, Point, Rect, surfaces};
use std::{fmt::Write, sync::{Arc, Mutex, mpsc}, time::{Duration, Instant}};
use windows::Win32::{Foundation::*, Graphics::{Dwm::*, Gdi::*}, System::{ProcessStatus::*, Threading::*}, UI::WindowsAndMessaging::*};
use winit::{
    application::ApplicationHandler, event::{ElementState, MouseButton, WindowEvent}, event_loop::{ActiveEventLoop, ControlFlow, EventLoop, EventLoopProxy},
    platform::windows::WindowAttributesExtWindows, raw_window_handle::{HasWindowHandle, RawWindowHandle}, window::{Window, WindowId},
};

enum Ask { Open(u32), Frozen(usize, Vec<u32>, u32), Close, Through(mpsc::Sender<(isize, isize)>), Quit }

/// Fenêtre d'un écran, gardée cachée et vidée entre deux captures.
struct Pane { window: Window, hwnd: HWND, screen: Screen, frozen: Vec<u32>, shown: Option<Dib> }

/// Image partagée avec GDI, où Skia dessine sans copie.
struct Dib { dc: HDC, bitmap: HBITMAP, bits: *mut u32, len: usize, width: usize }
impl Dib {
    fn new(w: i32, h: i32) -> Self {
        unsafe {
            let info = BITMAPINFO { bmiHeader: BITMAPINFOHEADER { biSize: size_of::<BITMAPINFOHEADER>() as u32, biWidth: w, biHeight: -h, biPlanes: 1, biBitCount: 32, ..Default::default() }, ..Default::default() };
            let dc = CreateCompatibleDC(None);
            let mut bits = std::ptr::null_mut();
            let bitmap = CreateDIBSection(Some(dc), &info, DIB_RGB_COLORS, &mut bits, None, 0).unwrap();
            SelectObject(dc, bitmap.into());
            Self { dc, bitmap, bits: bits as _, len: (w * h) as usize, width: w as usize }
        }
    }
    fn pixels(&mut self) -> &mut [u32] { unsafe { std::slice::from_raw_parts_mut(self.bits, self.len) } }
}
impl Drop for Dib { fn drop(&mut self) { unsafe { let _ = DeleteDC(self.dc); let _ = DeleteObject(self.bitmap.into()); } } }

struct App {
    real: bool,
    panes: Vec<Pane>,
    frame: Option<Window>, // cadre que les clics traversent
    capturer: Option<Arc<Capturer>>,
    to: EventLoopProxy<Ask>,
    done: mpsc::Sender<Said>,
    at: (i32, i32),
    anchor: Option<(i32, i32)>,
    font: Font,
}

enum Said { Ready(Vec<(Screen, isize)>), Painted(usize, Instant), Chosen((i32, i32, i32, i32), bool), Redrawn(f64) }

impl ApplicationHandler<Ask> for App {
    fn resumed(&mut self, el: &ActiveEventLoop) {
        if !self.panes.is_empty() { return; }
        let screens = screens::all();
        for screen in &screens {
            let window = el.create_window(Window::default_attributes().with_title("sélecteur").with_decorations(false).with_visible(false).with_active(false).with_resizable(false).with_skip_taskbar(true).with_undecorated_shadow(false)).unwrap();
            let RawWindowHandle::Win32(h) = window.window_handle().unwrap().as_raw() else { unreachable!() };
            let hwnd = HWND(h.hwnd.get() as _);
            unsafe { let _ = DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, &1i32 as *const _ as _, 4); }
            self.panes.push(Pane { window, hwnd, screen: screen.clone(), frozen: vec![], shown: None });
        }
        let frame = el.create_window(Window::default_attributes().with_title("cadre").with_decorations(false).with_visible(false).with_active(false).with_skip_taskbar(true).with_transparent(true)).unwrap();
        frame.set_cursor_hittest(false).unwrap();
        frame.set_content_protected(true);
        self.frame = Some(frame);
        if self.real { self.capturer = Some(Arc::new(Capturer::new(&screens).unwrap())); }
        self.done.send(Said::Ready(self.panes.iter().map(|p| (p.screen.clone(), p.hwnd.0 as isize)).collect())).unwrap();
    }

    fn user_event(&mut self, el: &ActiveEventLoop, ask: Ask) {
        match ask {
            Ask::Open(mark) => {
                self.anchor = None;
                for (i, p) in self.panes.iter().enumerate() {
                    let (s, to, capturer) = (p.screen.clone(), self.to.clone(), self.capturer.clone());
                    std::thread::spawn(move || {
                        let image = match capturer { Some(c) => c.freeze(&s).unwrap(), None => made(&s) };
                        let _ = to.send_event(Ask::Frozen(i, image, mark));
                    });
                }
            }
            Ask::Frozen(i, image, mark) => {
                let p = &mut self.panes[i];
                (p.frozen, p.shown) = (image, Some(Dib::new(p.screen.w, p.screen.h)));
                self.draw(i);
                let p = &mut self.panes[i];
                let w = p.screen.w as usize;
                for y in 20..24 { for x in 20..24 { p.shown.as_mut().unwrap().pixels()[y * w + x] = mark; } } // témoin, relu à l'écran
                unsafe {
                    let cloak = |on: i32| { let _ = DwmSetWindowAttribute(p.hwnd, DWMWA_CLOAK, &on as *const _ as _, 4); };
                    cloak(1); // sans quoi une image vide paraît un instant
                    SetWindowPos(p.hwnd, Some(HWND_TOPMOST), p.screen.x, p.screen.y, p.screen.w, p.screen.h, SWP_NOACTIVATE | SWP_SHOWWINDOW).unwrap();
                    p.paint();
                    cloak(0);
                }
                self.done.send(Said::Painted(i, Instant::now())).unwrap();
            }
            Ask::Close => {
                for p in &mut self.panes {
                    unsafe { SetWindowPos(p.hwnd, None, 0, 0, 1, 1, SWP_NOACTIVATE | SWP_HIDEWINDOW | SWP_NOZORDER).unwrap(); }
                    (p.frozen, p.shown) = (vec![], None);
                }
                if let Some(c) = &self.capturer { c.trim(); }
            }
            Ask::Through(to) => unsafe { // le cadre est posé sur le premier écran : qui reçoit un clic à cet endroit ?
                let (p, f) = (&self.panes[0], self.frame.as_ref().unwrap());
                let RawWindowHandle::Win32(h) = f.window_handle().unwrap().as_raw() else { unreachable!() };
                let f = HWND(h.hwnd.get() as _);
                SetWindowPos(f, Some(HWND_TOPMOST), p.screen.x + 100, p.screen.y + 100, 400, 300, SWP_NOACTIVATE | SWP_SHOWWINDOW).unwrap();
                let under = WindowFromPoint(POINT { x: p.screen.x + 200, y: p.screen.y + 200 });
                let mut affinity = 0;
                let _ = GetWindowDisplayAffinity(f, &mut affinity);
                let _ = to.send((under.0 as isize, affinity as isize));
                let _ = ShowWindow(f, SW_HIDE);
            },
            Ask::Quit => el.exit(),
        }
    }

    fn window_event(&mut self, _: &ActiveEventLoop, id: WindowId, event: WindowEvent) {
        let Some(i) = self.panes.iter().position(|p| p.window.id() == id) else { return };
        match event {
            WindowEvent::CursorMoved { position, .. } => {
                let s = &self.panes[i].screen;
                let before = self.zone();
                self.at = self.nearest((s.x + position.x.floor() as i32, s.y + position.y.floor() as i32));
                let t = Instant::now();
                for i in 0..self.panes.len() { if self.touches(i, before) || self.touches(i, self.zone()) { self.draw(i); self.panes[i].paint(); } }
                let _ = self.done.send(Said::Redrawn(t.elapsed().as_secs_f64() * 1000.0));
            }
            WindowEvent::MouseInput { state: ElementState::Pressed, button: MouseButton::Left, .. } => self.anchor = Some(self.at),
            WindowEvent::MouseInput { state: ElementState::Released, button: MouseButton::Left, .. } => if self.anchor.is_some() {
                let z = self.zone();
                let exact = self.panes.iter_mut().all(|p| p.exact(z));
                self.anchor = None;
                let _ = self.done.send(Said::Chosen(z, exact));
            },
            WindowEvent::RedrawRequested => self.panes[i].paint(),
            _ => {}
        }
    }
}

impl App {
    /// Zone tracée, les deux pixels compris ; vide sans premier coin.
    fn zone(&self) -> (i32, i32, i32, i32) {
        let Some(a) = self.anchor else { return (self.at.0, self.at.1, 0, 0) };
        (a.0.min(self.at.0), a.1.min(self.at.1), (a.0 - self.at.0).abs() + 1, (a.1 - self.at.1).abs() + 1)
    }
    fn nearest(&self, p: (i32, i32)) -> (i32, i32) {
        self.panes.iter().map(|q| (p.0.clamp(q.screen.x, q.screen.x + q.screen.w - 1), p.1.clamp(q.screen.y, q.screen.y + q.screen.h - 1))).min_by_key(|q| (q.0 - p.0).pow(2) + (q.1 - p.1).pow(2)).unwrap()
    }
    fn touches(&self, i: usize, z: (i32, i32, i32, i32)) -> bool {
        let (s, m) = (&self.panes[i].screen, 260); // la loupe déborde de la zone
        z.0 - m < s.x + s.w && z.0 + z.2 + m > s.x && z.1 - m < s.y + s.h && z.1 + z.3 + m > s.y
    }

    /// Image figée, voile hors de la zone, cadre, taille et loupe.
    fn draw(&mut self, i: usize) {
        let (z, at, font, held) = (self.zone(), self.at, self.font.clone(), self.anchor.is_some());
        let p = &mut self.panes[i];
        let (s, frozen) = (&p.screen, &p.frozen[..]);
        let Some(shown) = p.shown.as_mut() else { return };
        let (w, h) = (s.w as usize, s.h as usize);
        let rows = h.div_ceil(12);
        let (zx, zy, zr, zb) = (z.0 - s.x, z.1 - s.y, z.0 - s.x + z.2, z.1 - s.y + z.3);
        std::thread::scope(|t| for (n, part) in shown.pixels().chunks_mut(rows * w).enumerate() {
            t.spawn(move || for (k, row) in part.chunks_mut(w).enumerate() {
                let y = (n * rows + k) as i32;
                let from = &frozen[y as usize * w..][..w];
                let (a, b) = if y >= zy && y < zb { (zx.clamp(0, s.w) as usize, zr.clamp(0, s.w) as usize) } else { (0, 0) };
                let veil = |to: &mut [u32], from: &[u32]| for (o, c) in to.iter_mut().zip(from) { *o = 0xFF000000 | (c >> 1 & 0x7F7F7F); };
                veil(&mut row[..a], &from[..a]);
                row[a..b].copy_from_slice(&from[a..b]);
                veil(&mut row[b..], &from[b..]);
            });
        });
        let k = s.scale as f32;
        let bytes = unsafe { std::slice::from_raw_parts_mut(shown.bits as *mut u8, shown.len * 4) };
        let mut surface = surfaces::wrap_pixels(&ImageInfo::new((s.w, s.h), ColorType::BGRA8888, AlphaType::Opaque, None), bytes, w * 4, None).unwrap();
        let c = surface.canvas();
        let mut pen = Paint::default();
        pen.set_color(Color::from_rgb(0xFF, 0xB0, 0)).set_style(PaintStyle::Stroke).set_stroke_width((2.0 * k).round());
        if held { c.draw_rect(Rect::from_ltrb(zx as f32, zy as f32, zr as f32, zb as f32).with_outset((k.round(), k.round())), &pen); }
        let (x, y) = (at.0 - s.x, at.1 - s.y);
        if x < 0 || y < 0 || x >= s.w || y >= s.h { return; }
        let (cells, size) = (17, (8.0 * k).round() as i32); // loupe de 17 × 17 pixels, agrandis 8 fois
        let side = cells * size;
        let (lx, ly) = (if x + 24 + side > s.w { x - 24 - side } else { x + 24 }, if y + 24 + side + 30 > s.h { y - 54 - side } else { y + 24 });
        let mut fill = Paint::default();
        for j in 0..cells { for i in 0..cells {
            let (px, py) = (x + i - cells / 2, y + j - cells / 2);
            fill.set_color(if px >= 0 && py >= 0 && px < s.w && py < s.h { Color::new(frozen[py as usize * w + px as usize]) } else { Color::BLACK });
            c.draw_irect(skia_safe::IRect::from_xywh(lx + i * size, ly + j * size, size, size), &fill);
        } }
        c.draw_rect(Rect::from_xywh(lx as f32, ly as f32, side as f32, side as f32), &pen);
        fill.set_color(Color::from_rgb(0x15, 0x18, 0x1E));
        c.draw_rect(Rect::from_xywh(lx as f32, (ly + side) as f32, side as f32, 26.0 * k), &fill);
        fill.set_color(Color::WHITE).set_anti_alias(true);
        c.draw_str(format!("{} × {}", z.2, z.3), Point::new(lx as f32 + 8.0 * k, (ly + side) as f32 + 18.0 * k), &font.with_size(14.0 * k).unwrap(), &fill);
    }
}

impl Pane {
    fn paint(&self) {
        let Some(d) = &self.shown else { return };
        unsafe {
            let dc = GetDC(Some(self.hwnd));
            let _ = BitBlt(dc, 0, 0, self.screen.w, self.screen.h, Some(d.dc), 0, 0, SRCCOPY);
            let _ = GdiFlush();
            ReleaseDC(Some(self.hwnd), dc);
        }
    }
    /// Dans la zone, l'image montrée est celle figée, hors du cadre et de la loupe.
    fn exact(&mut self, z: (i32, i32, i32, i32)) -> bool {
        let (w, s) = (self.screen.w as usize, &self.screen);
        let Some(d) = self.shown.as_mut() else { return true };
        let (x0, x1, y0, y1) = ((z.0 - s.x).max(0), (z.0 - s.x + z.2).min(s.w), (z.1 - s.y).max(0), (z.1 - s.y + z.3).min(s.h));
        debug_assert_eq!(d.width, w);
        let px = d.pixels();
        let (mut same, mut wrong) = (0u64, 0u64);
        for y in y0..y1 { for x in x0..x1 { let i = y as usize * w + x as usize; if px[i] == self.frozen[i] { same += 1 } else { wrong += 1 } } }
        wrong <= 40_000.min(same) // la loupe couvre au plus 17 × 8 pixels de côté, à 150 %
    }
}

/// Image fabriquée : chaque pixel dit sa place.
fn made(s: &Screen) -> Vec<u32> { (0..s.w * s.h).map(|i| 0xFF000000 | ((i % s.w) as u32 * 7 & 0xFF) << 16 | ((i / s.w) as u32 * 5 & 0xFF) << 8 | (i as u32 / 97 & 0xFF)).collect() }

fn main() {
    let real = std::env::args().nth(1).as_deref() == Some("reel");
    let el = EventLoop::<Ask>::with_user_event().build().unwrap();
    el.set_control_flow(ControlFlow::Wait);
    let (done, said) = mpsc::channel();
    let to = el.create_proxy();
    let font = Font::from_typeface(FontMgr::new().legacy_make_typeface("Segoe UI", FontStyle::normal()).unwrap(), 14.0);
    let report = Arc::new(Mutex::new(String::new()));
    let (out, proxy) = (report.clone(), to.clone());
    let test = std::thread::spawn(move || { let r = script(real, &proxy, &said); out.lock().unwrap().push_str(&r); let _ = proxy.send_event(Ask::Quit); });
    el.run_app(&mut App { real, panes: vec![], frame: None, capturer: None, to, done, at: (0, 0), anchor: None, font }).unwrap();
    test.join().unwrap();
    std::fs::write(std::env::temp_dir().join("rust-selector.txt"), &*report.lock().unwrap()).unwrap();
}

/// Déroulé de l'essai, hors du fil de l'interface. La souris est simulée par des messages : la vraie ne bouge pas.
fn script(real: bool, to: &EventLoopProxy<Ask>, said: &mpsc::Receiver<Said>) -> String {
    let mut r = String::new();
    let Said::Ready(screens) = said.recv().unwrap() else { unreachable!() };
    for (s, _) in &screens { writeln!(r, "écran {} : {}x{} en ({}, {}), {:.0} %, {}", s.name, s.w, s.h, s.x, s.y, s.scale * 100.0, s.white.map_or("SDR".into(), |w| format!("HDR, blanc {:.0} nits", w * 80.0))).unwrap(); }
    std::thread::sleep(Duration::from_millis(500));
    let open = |mark: u32| -> (f64, f64) {
        let t = Instant::now();
        to.send_event(Ask::Open(mark)).ok().unwrap();
        let mut last = t;
        for _ in &screens { loop { if let Said::Painted(_, at) = said.recv_timeout(Duration::from_secs(5)).expect("écran jamais peint") { last = last.max(at); break; } } }
        let drawn = (last - t).as_secs_f64() * 1000.0;
        if real { unsafe { // le témoin est relu sur l'écran lui-même
            let dc = GetDC(None);
            let seen = COLORREF(mark >> 16 & 0xFF | mark & 0xFF00 | (mark & 0xFF) << 16);
            while !screens.iter().all(|(s, _)| GetPixel(dc, s.x + 21, s.y + 21) == seen) { assert!(t.elapsed() < Duration::from_secs(3), "témoin jamais vu"); }
            ReleaseDC(None, dc);
        } }
        (drawn, t.elapsed().as_secs_f64() * 1000.0)
    };
    let (mut drawn, mut seen) = (vec![], vec![]);
    for i in 0..50u32 {
        let (d, s) = open(0xFF102030 + i * 0x030507);
        if i == 0 { writeln!(r, "première ouverture : peinte en {d:.0} ms, vue en {s:.0} ms").unwrap(); } else { drawn.push(d); seen.push(s); }
        to.send_event(Ask::Close).ok().unwrap();
        std::thread::sleep(Duration::from_millis(if real { 250 } else { 60 }));
    }
    let p = |v: &mut Vec<f64>, q: f64| { v.sort_by(f64::total_cmp); v[((v.len() as f64 * q) as usize).min(v.len() - 1)] };
    writeln!(r, "ouverture, 49 essais : peinte p50 {:.0} ms, p95 {:.0} ms{}", p(&mut drawn, 0.5), p(&mut drawn, 0.95), if real { format!(" ; vue à l'écran p50 {:.0} ms, p95 {:.0} ms, max {:.0} ms", p(&mut seen, 0.5), p(&mut seen, 0.95), p(&mut seen, 1.0)) } else { String::new() }).unwrap();

    // Zones : dans un écran, d'un écran à l'autre, jusqu'aux bords.
    open(0xFF445566);
    let send = |h: isize, m: u32, x: i32, y: i32, w: usize| unsafe { PostMessageW(Some(HWND(h as _)), m, WPARAM(w), LPARAM(((y as u16 as u32) << 16 | x as u16 as u32) as isize)).unwrap() };
    let (left, right) = (screens.iter().min_by_key(|(s, _)| s.x).unwrap(), screens.iter().max_by_key(|(s, _)| s.x).unwrap());
    let mut times = vec![];
    let mut zones = vec![("dans un écran", left, (500, 300), (1299, 799)), ("à rebours", left, (1299, 799), (500, 300)), ("un écran entier", right, (0, 0), (right.0.w - 1, right.0.h - 1))];
    zones.push(("de gauche à droite, sur tous les écrans", left, (left.0.w - 40, 200), (right.0.x - left.0.x + 300, 900)));
    for (name, (s, h), a, b) in zones {
        send(*h, WM_MOUSEMOVE, a.0, a.1, 0);
        send(*h, WM_LBUTTONDOWN, a.0, a.1, 1);
        for i in 1..=20 { send(*h, WM_MOUSEMOVE, a.0 + (b.0 - a.0) * i / 20, a.1 + (b.1 - a.1) * i / 20, 1); std::thread::sleep(Duration::from_millis(12)); }
        send(*h, WM_LBUTTONUP, b.0, b.1, 0);
        let want = (s.x + a.0.min(b.0), s.y + a.1.min(b.1), (a.0 - b.0).abs() + 1, (a.1 - b.1).abs() + 1);
        loop { match said.recv_timeout(Duration::from_secs(5)).expect("zone jamais rendue") {
            Said::Redrawn(ms) => times.push(ms),
            Said::Chosen(z, exact) => { writeln!(r, "{} zone {name} : {z:?}{}", if z == want && exact { "ok   " } else { "ÉCHEC" }, if z == want { if exact { "" } else { ", pixels différents" } } else { ", attendue autre" }).unwrap(); break; }
            _ => {}
        } }
    }
    writeln!(r, "suivi de la souris : p50 {:.1} ms, p95 {:.1} ms", p(&mut times, 0.5), p(&mut times, 0.95)).unwrap();
    let (tx, rx) = mpsc::channel();
    to.send_event(Ask::Through(tx)).ok().unwrap();
    let (under, affinity) = rx.recv().unwrap();
    writeln!(r, "{} le cadre laisse passer les clics ; {} il est exclu des captures ({affinity:#x})", if under == screens[0].1 { "ok   " } else { "ÉCHEC" }, if affinity == 0x11 { "ok   " } else { "ÉCHEC" }).unwrap();
    to.send_event(Ask::Close).ok().unwrap();
    for i in 0..10 { open(0xFF778899 + i); to.send_event(Ask::Close).ok().unwrap(); std::thread::sleep(Duration::from_millis(200)); }
    let cpu = || unsafe { let mut t = [FILETIME::default(); 4]; let [a, b, c, d] = &mut t; GetProcessTimes(GetCurrentProcess(), a, b, c, d).unwrap(); [t[2], t[3]].iter().map(|f| (f.dwHighDateTime as u64) << 32 | f.dwLowDateTime as u64).sum::<u64>() as f64 / 1e4 };
    std::thread::sleep(Duration::from_secs(5));
    let before = cpu();
    std::thread::sleep(Duration::from_secs(55));
    let mut m = PROCESS_MEMORY_COUNTERS_EX2 { cb: size_of::<PROCESS_MEMORY_COUNTERS_EX2>() as u32, ..Default::default() };
    unsafe { let _ = GetProcessMemoryInfo(GetCurrentProcess(), &raw mut m as *mut PROCESS_MEMORY_COUNTERS, m.cb); }
    writeln!(r, "une minute après dix captures : {:.0} Mo en mémoire privée, {:.3} % du processeur", m.PrivateWorkingSetSize as f64 / 1048576.0, (cpu() - before) / 55_000.0 * 100.0 / std::thread::available_parallelism().unwrap().get() as f64).unwrap();
    r
}
