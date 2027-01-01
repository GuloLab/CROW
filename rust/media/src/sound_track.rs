//! Un son ramené sur l'horloge de la vidéo, en 48 kHz stéréo (P-06). Chaque bloc est placé d'après l'heure où il a été capté, jamais
//! d'après le nombre d'échantillons reçus : un micro de webcam dérive de 120 ms par heure, et un son arrêté ne livre aucun bloc.
use crate::TICKS_PER_SECOND;
use std::{io, sync::{Arc, Mutex, atomic::{AtomicBool, Ordering::Relaxed}}, time::{Duration, Instant}};

pub const RATE: i32 = 48_000;
const RING: i64 = RATE as i64 * 4;

pub struct SoundTrack {
    ring: Vec<f32>,
    next: Option<f64>,
    gap: f64,
    left: f32, // dernier échantillon reçu
    right: f32,
    mixed: i64,
    late: u64,
}

impl Default for SoundTrack {
    fn default() -> Self { SoundTrack { ring: vec![0.0; RING as usize * 2], next: None, gap: 0.0, left: 0.0, right: 0.0, mixed: 0, late: 0 } }
}

impl SoundTrack {
    /// Échantillons arrivés trop tard pour être mixés.
    pub fn late(&self) -> u64 { self.late }

    /// `block` : gauche et droite alternées. `at` : rang du premier échantillon dans la vidéo, d'après son heure ; négatif avant le départ.
    /// `silent` : le contenu du bloc est à ignorer.
    pub fn place(&mut self, block: &[f32], at: f64, silent: bool) {
        let count = block.len() / 2;
        let next = match self.next {
            Some(next) if (at - next).abs() <= (RATE / 20) as f64 => { self.gap += (at - next - self.gap) * 0.05; next } // les heures fournies tremblent
            _ => { (self.gap, self.left, self.right) = (0.0, 0.0, 0.0); at } // plus de 50 ms : un trou, laissé en silence
        };
        let step = 1.0 / (1.0 + (self.gap / RATE as f64).clamp(-0.002, 0.002)); // rattrapage inaudible
        let length = count as f64 / step;
        let mut k = next.ceil() as i64;
        while (k as f64) < next + length {
            if k < self.mixed {
                if k >= 0 { self.late += 1; }
            } else {
                let x = (k as f64 - next) * step;
                let i = x as usize;
                if !silent && i < count && k < self.mixed + RING {
                    let a = (x - i as f64) as f32;
                    let (l, r) = if i == 0 { (self.left, self.right) } else { (block[i * 2 - 2], block[i * 2 - 1]) };
                    let q = (k % RING) as usize * 2;
                    self.ring[q] = l + (block[i * 2] - l) * a;
                    self.ring[q + 1] = r + (block[i * 2 + 1] - r) * a;
                }
            }
            k += 1;
        }
        (self.left, self.right) = if silent || count == 0 { (0.0, 0.0) } else { (block[count * 2 - 2], block[count * 2 - 1]) };
        self.next = Some(next + length);
    }

    /// Pause : le prochain bloc sera placé exactement à son heure, sans rattrapage.
    pub fn interrupt(&mut self) { self.next = None; }

    /// Ajoute au mélange ce qui a été entendu à partir du rang donné. Les rangs se suivent d'un appel à l'autre.
    pub fn mix_into(&mut self, mix: &mut [f32], from: i64) {
        for (i, pair) in mix.as_chunks_mut::<2>().0.iter_mut().enumerate() {
            let q = ((from + i as i64) % RING) as usize * 2;
            pair[0] += self.ring[q];
            pair[1] += self.ring[q + 1];
            (self.ring[q], self.ring[q + 1]) = (0.0, 0.0);
        }
        self.mixed = from + mix.len() as i64 / 2;
    }
}

/// Entre deux essais d'ouverture, ou deux contrôles du périphérique par défaut.
pub const SOUND_RETRY: Duration = Duration::from_millis(500);

/// Une source de son (ordinateur ou micro), partagée entre le fil qui l'écoute et celui de la vidéo. Absente ou débranchée, elle donne du silence (REC-10).
pub struct SoundState {
    pub microphone: bool,
    track: Mutex<SoundTrack>,
    since: Instant,
    ready: AtomicBool,
    missing: AtomicBool,
    loud: AtomicBool,
}

impl SoundState {
    pub fn new(microphone: bool) -> Arc<SoundState> {
        Arc::new(SoundState { microphone, track: Mutex::default(), since: Instant::now(), ready: false.into(), missing: false.into(), loud: false.into() })
    }

    /// Le premier essai a eu lieu, réussi ou non.
    pub fn ready(&self) -> bool { self.ready.load(Relaxed) }
    /// Introuvable, débranché ou refusé en ce moment.
    pub fn missing(&self) -> bool { self.missing.load(Relaxed) }
    /// Rien d'entendu du tout, pas même un souffle, en cinq secondes : sans doute coupé, ou un casque posé sur sa base.
    /// Un silence plus tard est normal : certains micros coupent le bruit entre deux phrases.
    pub fn mute(&self) -> bool { !self.missing() && !self.loud.load(Relaxed) && self.since.elapsed() > Duration::from_secs(5) }
    pub fn late(&self) -> u64 { self.track.lock().unwrap().late() }

    /// Le périphérique s'est ouvert, ou non.
    pub fn opened(&self, ok: bool) {
        self.missing.store(!ok, Relaxed);
        self.ready.store(true, Relaxed);
    }

    /// La vidéo reprend à zéro : ce qui était placé ne l'est plus.
    pub fn restart(&self) { *self.track.lock().unwrap() = SoundTrack::default(); }

    /// Un bloc capté. `at` : sa place dans la vidéo (`RecordClock::at`), `None` s'il n'est pas filmé.
    pub fn heard(&self, block: &[f32], at: Option<i64>, silent: bool) {
        // −94 dB : même filtré, un micro ouvert fait mieux
        if !silent && block.iter().any(|s| !(-0.00002..=0.00002).contains(s)) { self.loud.store(true, Relaxed); }
        let mut track = self.track.lock().unwrap();
        match at {
            Some(t) => track.place(block, t as f64 * (RATE as f64 / TICKS_PER_SECOND as f64), silent),
            None => track.interrupt(),
        }
    }
}

/// Le mélange écrit dans la vidéo.
#[derive(Default)]
pub struct Mixer {
    /// Échantillons de son écrits.
    pub heard: i64,
}

impl Mixer {
    /// Écrit le son jusqu'à ce rang, par blocs d'un dixième de seconde au plus ; sans source, rien.
    pub fn write(&mut self, sounds: &[Arc<SoundState>], until: i64, mut write: impl FnMut(&[f32], i64) -> io::Result<()>) -> io::Result<()> {
        let mut mix = vec![0.0; (RATE / 10 * 2) as usize];
        while !sounds.is_empty() && self.heard < until {
            let block = &mut mix[..((RATE / 10) as i64).min(until - self.heard) as usize * 2];
            block.fill(0.0);
            for s in sounds { s.track.lock().unwrap().mix_into(block, self.heard); }
            write(block, self.heard)?;
            self.heard += block.len() as i64 / 2;
        }
        Ok(())
    }
}
