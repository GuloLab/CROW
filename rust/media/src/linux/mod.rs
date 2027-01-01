//! Ce que Linux fait : images, fichiers et son par GStreamer, chargé à la demande. Mêmes noms que `windows`, pour que le programme ne fasse pas de différence.
#![allow(unsafe_code)]
pub mod export;
pub mod file;
pub mod film;
pub mod gst;
pub mod player;
pub mod reader;
pub mod sound;
pub mod webcam;

/// Horloge du système, en unités de 100 ns : celle dont GStreamer date aussi le son.
pub fn now() -> i64 {
    unsafe extern "C" { fn clock_gettime(clock: i32, time: *mut [i64; 2]) -> i32; }
    const MONOTONIC: i32 = 1;
    let mut t = [0; 2];
    unsafe { clock_gettime(MONOTONIC, &mut t) };
    t[0] * 10_000_000 + t[1] / 100
}
