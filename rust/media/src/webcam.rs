//! Webcam dans la vidéo (OVL-05) : sa place et sa forme, et la dernière image reçue. La caméra elle-même est fournie par l'appelant.
pub use crow_core::settings::{WebcamCorner, WebcamLook, WebcamSize};
use std::{io, sync::{Arc, Condvar, Mutex}, thread, time::{Duration, Instant}};

/// Environ 720 lignes à 30 images par seconde : au-delà, l'incrustation n'y gagne rien. Le format le moins pénalisé est choisi.
pub fn penalty(width: i32, height: i32, fps: f64) -> f64 {
    let rate = if fps < 24.0 { 10.0 + 24.0 - fps } else if fps > 31.0 { (fps - 30.0) / 30.0 } else { 0.0 };
    (height - 720).abs() as f64 / 72.0 + rate + (width as f64 / height as f64 - 16.0 / 9.0).abs()
}

const RETRY: Duration = Duration::from_millis(1500);
/// Sans image depuis ce temps, la caméra est rouverte.
const FROZEN: Duration = Duration::from_millis(5000);

#[derive(Default)]
struct State {
    pixels: Vec<u8>,
    width: i32,
    height: i32,
    version: u64,
    last: Option<Instant>,
    missing: bool,
    closed: bool,
}

/// Dernière image de la webcam. Perdue ou prise par un autre programme, elle est redemandée sans arrêt.
#[derive(Default)]
pub struct Webcam {
    state: Mutex<State>,
    closing: Condvar,
}

impl Webcam {
    /// `film` ouvre la caméra et la lit jusqu'à la fermeture (`is_closed`) ; il rend une erreur si elle manque, ne répond plus ou se fige (`is_frozen`).
    /// La lumière de l'appareil doit s'éteindre quand il rend la main.
    pub fn open(mut film: impl FnMut(&Arc<Webcam>) -> io::Result<()> + Send + 'static) -> Arc<Webcam> {
        let camera = Arc::new(Webcam::default());
        let mine = camera.clone();
        thread::spawn(move || {
            while !mine.is_closed() {
                mine.state.lock().unwrap().last = Some(Instant::now());
                if film(&mine).is_err() && !mine.is_closed() {
                    mine.state.lock().unwrap().missing = true;
                    mine.clear();
                }
                let state = mine.state.lock().unwrap();
                drop(mine.closing.wait_timeout_while(state, RETRY, |s| !s.closed).unwrap());
            }
        });
        camera
    }

    pub fn is_closed(&self) -> bool { self.state.lock().unwrap().closed }
    /// Introuvable, occupée, ou refusée par les réglages de confidentialité.
    pub fn missing(&self) -> bool { self.state.lock().unwrap().missing }
    pub fn is_frozen(&self) -> bool { self.state.lock().unwrap().last.is_some_and(|l| l.elapsed() > FROZEN) }

    pub fn close(&self) {
        self.state.lock().unwrap().closed = true;
        self.closing.notify_all();
    }

    /// Donne l'image (pixels BGRA, largeur et hauteur, nulles s'il n'y en a plus) si elle a changé depuis la version `seen`.
    pub fn read(&self, seen: &mut u64, used: impl FnOnce(&[u8], i32, i32)) -> bool {
        let s = self.state.lock().unwrap();
        if *seen == s.version { return false; }
        *seen = s.version;
        used(&s.pixels, s.width, s.height);
        true
    }

    /// Une image est arrivée : `fill` en écrit les pixels.
    pub fn put(&self, width: i32, height: i32, fill: impl FnOnce(&mut [u8])) {
        let mut s = self.state.lock().unwrap();
        if s.closed { return; }
        s.pixels.resize(width as usize * height as usize * 4, 0);
        fill(&mut s.pixels);
        (s.width, s.height, s.last) = (width, height, Some(Instant::now()));
        s.missing &= width == 0;
        s.version += 1;
    }

    pub fn clear(&self) { self.put(0, 0, |_| {}); }
}
