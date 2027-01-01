//! Écoute le son de l'ordinateur ou le micro, sans jamais arrêter la vidéo : un périphérique absent ou débranché donne du silence, puis est rouvert (REC-10).
use crate::{recording::{Recorder, SoundInput}, sound_track::{RATE, SOUND_RETRY, SoundState}};
use crow_core::log;
use std::{sync::{Arc, atomic::{AtomicBool, Ordering::Relaxed}}, thread, time::{Duration, Instant}};
use windows::{Win32::{Media::{Audio::*, Multimedia::WAVE_FORMAT_IEEE_FLOAT}, System::{Com::*, Threading::THREAD_PRIORITY_HIGHEST}}, core::*};

/// Une source ouverte ; son fil s'arrête avec elle, sans être attendu : un pilote peut mettre des secondes à répondre.
pub struct Listening(Arc<AtomicBool>);
impl Drop for Listening { fn drop(&mut self) { self.0.store(true, Relaxed); } }

/// `test` : un son fabriqué, rien n'est écouté.
pub fn listen(input: SoundInput, state: Arc<SoundState>, recorder: Arc<Recorder>, test: bool) -> Listening {
    let stop = Arc::new(AtomicBool::new(false));
    let over = stop.clone();
    thread::spawn(move || {
        super::priority(THREAD_PRIORITY_HIGHEST);
        if test { return super::fake::sound(&state, &recorder, &over); }
        let _ = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };
        while !over.load(Relaxed) {
            let Err(e) = hear(&input, &state, &recorder, &over) else { continue };
            if !state.missing() { log::info_numbers(if input.microphone { "Micro perdu" } else { "Son de l'ordinateur perdu" }, &[e.code().0 as i64]); } // une fois, pas à chaque essai
            state.opened(false);
            thread::sleep(SOUND_RETRY);
        }
        if state.late() > 0 { log::info_numbers(if input.microphone { "Micro, échantillons en retard" } else { "Son, échantillons en retard" }, &[state.late() as i64]); }
        unsafe { CoUninitialize() };
    });
    Listening(stop)
}

pub fn has_microphone() -> bool {
    unsafe {
        CoCreateInstance::<_, IMMDeviceEnumerator>(&MMDeviceEnumerator, None, CLSCTX_ALL).and_then(|d| d.GetDefaultAudioEndpoint(eCapture, eConsole)).is_ok()
    }
}

fn find(devices: &IMMDeviceEnumerator, input: &SoundInput) -> Result<IMMDevice> {
    match &input.device {
        Some(id) => unsafe { devices.GetDevice(&HSTRING::from(id)) },
        None => unsafe { devices.GetDefaultAudioEndpoint(if input.microphone { eCapture } else { eRender }, eConsole) },
    }
}

fn name(device: &IMMDevice) -> Result<Vec<u16>> {
    unsafe {
        let id = device.GetId()?;
        let name = id.as_wide().to_vec();
        CoTaskMemFree(Some(id.as_ptr().cast()));
        Ok(name)
    }
}

/// Jusqu'à l'arrêt, ou jusqu'à ce qu'un autre périphérique devienne celui par défaut.
fn hear(input: &SoundInput, state: &SoundState, recorder: &Recorder, over: &AtomicBool) -> Result<()> {
    unsafe {
        let devices: IMMDeviceEnumerator = CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)?;
        let device = find(&devices, input)?;
        let id = name(&device)?;
        let client: IAudioClient = device.Activate(CLSCTX_ALL, None)?;
        let format = WAVEFORMATEX { wFormatTag: WAVE_FORMAT_IEEE_FLOAT as u16, nChannels: 2, nSamplesPerSec: RATE as u32, nAvgBytesPerSec: RATE as u32 * 8, nBlockAlign: 8, wBitsPerSample: 32, cbSize: 0 };
        // Windows convertit lui-même la cadence et les canaux : un son 5.1 garde sa voie centrale.
        let flags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY | if input.microphone { 0 } else { AUDCLNT_STREAMFLAGS_LOOPBACK };
        client.Initialize(AUDCLNT_SHAREMODE_SHARED, flags, 2_000_000, 0, &format, None)?;
        let capture: IAudioCaptureClient = client.GetService()?;
        client.Start()?;
        state.opened(true);
        let mut check = Instant::now();
        while !over.load(Relaxed) {
            while capture.GetNextPacketSize()? > 0 {
                let (mut data, mut count, mut flags, mut heard) = (std::ptr::null_mut(), 0, 0, 0);
                capture.GetBuffer(&mut data, &mut count, &mut flags, None, Some(&mut heard))?;
                let silent = flags & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 != 0;
                let block = if data.is_null() { &[] } else { std::slice::from_raw_parts(data as *const f32, count as usize * 2) };
                state.heard(block, recorder.clock().at(heard as i64), silent);
                capture.ReleaseBuffer(count)?;
            }
            thread::sleep(Duration::from_millis(5));
            if input.device.is_some() || check.elapsed() < SOUND_RETRY { continue; }
            check = Instant::now();
            if name(&find(&devices, input)?)? != id { break; }
        }
        client.Stop()
    }
}
