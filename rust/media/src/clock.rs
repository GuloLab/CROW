//! Heure de la vidéo, commune à l'image et au son : celle de l'ordinateur, pauses déduites.
use std::sync::{Mutex, MutexGuard};

/// L'heure est donnée par l'appelant : sous Windows, `QueryPerformanceCounter`, dont le système date aussi le son.
#[derive(Default)]
pub struct RecordClock(Mutex<State>);

#[derive(Default)]
struct State {
    start: Option<i64>,
    pauses: Vec<(i64, i64)>, // la dernière, si elle dure encore, finit à i64::MAX
}

impl State {
    fn paused(&self) -> bool { self.pauses.last().is_some_and(|p| p.1 == i64::MAX) }
    fn filmed(&self, start: i64, time: i64) -> i64 {
        self.pauses.iter().fold(time - start, |t, &(from, to)| t - (to.min(time) - from.max(start)).max(0))
    }
}

impl RecordClock {
    fn state(&self) -> MutexGuard<'_, State> { self.0.lock().unwrap() }

    pub fn start(&self, now: i64) { self.state().start = Some(now); }

    pub fn is_paused(&self) -> bool { self.state().paused() }

    pub fn pause(&self, now: i64) {
        let mut s = self.state();
        if !s.paused() { s.pauses.push((now, i64::MAX)); }
    }

    pub fn resume(&self, now: i64) {
        if let Some(last) = self.state().pauses.last_mut().filter(|p| p.1 == i64::MAX) { last.1 = now; }
    }

    /// Place de cet instant dans la vidéo, négative s'il précède la première image ; `None` pendant une pause, ou tant que la vidéo n'a pas commencé.
    pub fn at(&self, time: i64) -> Option<i64> {
        let s = self.state();
        let start = s.start?;
        (!s.pauses.iter().any(|&(from, to)| time >= from && time < to)).then(|| s.filmed(start, time))
    }

    /// Durée filmée jusqu'à cet instant, figée pendant une pause.
    pub fn elapsed(&self, time: i64) -> i64 {
        let s = self.state();
        s.start.map_or(0, |start| s.filmed(start, time))
    }
}
