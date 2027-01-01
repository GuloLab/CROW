//! Ce que `media` demande à Windows : Windows.Graphics.Capture, Direct3D 11, Media Foundation et le son. Seul dossier de la crate où `unsafe` est permis.
#![allow(unsafe_code)]

pub mod compositor;
pub mod device;
pub mod export;
pub mod fake;
pub mod file;
pub mod film;
pub mod mf;
pub mod player;
pub mod reader;
pub mod scaler;
pub mod shared;
pub mod sound;
pub mod voice;
pub mod webcam;
#[cfg(test)]
mod tests;
#[cfg(test)]
mod video_tests;

use std::{sync::LazyLock, time::Duration};
use windows::Win32::{Foundation::HANDLE, System::{Performance::*, Threading::*}};

/// `QueryPerformanceCounter` en unités de 100 ns : l'horloge dont Windows date aussi le son et les images de l'écran.
pub fn now() -> i64 {
    static FREQUENCY: LazyLock<i64> = LazyLock::new(|| { let mut f = 0; let _ = unsafe { QueryPerformanceFrequency(&mut f) }; f.max(1) });
    let mut t = 0;
    let _ = unsafe { QueryPerformanceCounter(&mut t) };
    (t as i128 * 10_000_000 / *FREQUENCY as i128) as i64
}

/// Minuterie de précision : les autres se relâchent quand CROW n'a aucune fenêtre visible.
pub(crate) struct Timer(HANDLE);

impl Timer {
    pub fn new() -> Timer { Timer(unsafe { CreateWaitableTimerExW(None, None, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS.0) }.unwrap_or_default()) }

    pub fn wait(&self, time: Duration) {
        if time.is_zero() { return; }
        let due = -(time.as_nanos() as i64 / 100); // négatif : à partir de maintenant
        if self.0.is_invalid() || unsafe { SetWaitableTimer(self.0, &due, 0, None, None, false) }.is_err() { return std::thread::sleep(time); }
        unsafe { WaitForSingleObject(self.0, INFINITE) };
    }
}
impl Drop for Timer { fn drop(&mut self) { if !self.0.is_invalid() { let _ = unsafe { windows::Win32::Foundation::CloseHandle(self.0) }; } } }

fn priority(level: THREAD_PRIORITY) { let _ = unsafe { SetThreadPriority(GetCurrentThread(), level) }; }
