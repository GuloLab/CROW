//! Écoute le son de l'ordinateur ou le micro par PulseAudio, que PipeWire imite. Un périphérique absent ou débranché donne du silence, puis est rouvert (REC-10).
use super::gst::{self, Chain};
use crate::{recording::{Recorder, SoundInput}, sound_track::{RATE, SOUND_RETRY, SoundState}};
use crow_core::log;
use std::{io, sync::{Arc, atomic::{AtomicBool, Ordering::Relaxed}}, thread};

/// Une source ouverte ; son fil s'arrête avec elle, sans être attendu.
pub struct Listening(Arc<AtomicBool>);
impl Drop for Listening { fn drop(&mut self) { self.0.store(true, Relaxed); } }

/// `test` : un son fabriqué, rien n'est écouté.
pub fn listen(input: SoundInput, state: Arc<SoundState>, recorder: Arc<Recorder>, test: bool) -> Listening {
    let stop = Arc::new(AtomicBool::new(false));
    let over = stop.clone();
    thread::spawn(move || {
        while !over.load(Relaxed) {
            let Err(e) = hear(&input, &state, &recorder, &over, test) else { continue };
            if !state.missing() { log::error(if input.microphone { "Micro" } else { "Son de l'ordinateur" }, &e); } // une fois, pas à chaque essai
            state.opened(false);
            thread::sleep(SOUND_RETRY);
        }
        if state.late() > 0 { log::info_numbers(if input.microphone { "Micro, échantillons en retard" } else { "Son, échantillons en retard" }, &[state.late() as i64]); }
    });
    Listening(stop)
}

fn source(input: &SoundInput, test: bool) -> io::Result<Chain> {
    let from = if test { "audiotestsrc name=source is-live=true wave=ticks" } else { "pulsesrc name=source client-name=CROW buffer-time=200000 latency-time=10000" };
    let chain = Chain::new(&format!("{from} ! audioconvert ! audioresample ! audio/x-raw,format=F32LE,layout=interleaved,rate={RATE},channels=2 ! appsink name=out sync=false max-buffers=400 drop=true"))?;
    if test { return Ok(chain); }
    // Le son de l'ordinateur est ce que joue la sortie par défaut.
    chain.set("source", c"device", input.device.as_deref().unwrap_or(if input.microphone { "@DEFAULT_SOURCE@" } else { "@DEFAULT_MONITOR@" }))
}

/// Jusqu'à l'arrêt. En échec si le périphérique manque ou se débranche.
fn hear(input: &SoundInput, state: &SoundState, recorder: &Recorder, over: &AtomicBool, test: bool) -> io::Result<()> {
    let chain = source(input, test)?.use_clock().playing()?;
    if !chain.ready(3000) { chain.check()?; }
    state.opened(true);
    while !over.load(Relaxed) {
        let Some(sample) = chain.pull("out", 100) else {
            chain.check()?;
            if chain.is_done("out") { return Err(io::Error::other("Son arrêté.")); }
            continue;
        };
        state.heard(&sample.floats()?, recorder.clock().at((chain.start() + sample.time()) / 100), false);
    }
    Ok(())
}

/// Un micro est branché : PulseAudio en propose toujours un, qui peut n'être que l'écho des haut-parleurs.
pub fn has_microphone() -> bool {
    let input = SoundInput { microphone: true, device: None };
    gst::missing().is_empty() && source(&input, false).and_then(Chain::playing).is_ok_and(|c| c.ready(1000))
}
