//! Le son d'une vidéo qu'on regarde, par la sortie audio de Windows. C'est lui qui donne l'heure aux images.
use super::reader;
use crate::{cut::VideoCut, rules::VideoInfo, sound_track::RATE};
use std::{io, time::Duration};
use windows::Win32::{Media::{Audio::*, KernelStreaming::WAVE_FORMAT_EXTENSIBLE, Multimedia::KSDATAFORMAT_SUBTYPE_IEEE_FLOAT}, System::Com::*};

const AHEAD: i64 = 10_000_000; // une seconde d'avance : aller à un autre passage de l'image n'interrompt pas le son

pub struct Voice { out: IAudioClient, to: IAudioRenderClient, clock: IAudioClock, speed: u64, room: u32, sound: Box<dyn Iterator<Item = io::Result<Vec<f32>>>>, left: Vec<f32> }

impl Voice {
    /// Joue la vidéo découpée à partir de ce rang. Erreur sans sortie audio : la vidéo se regarde alors sans son.
    pub fn new(video: &VideoInfo, cut: &VideoCut, rank: i32) -> io::Result<Voice> {
        let rest = match cut.frame_at(rank) { Some(from) if from > 0 => cut.move_start(from), _ => cut.clone() };
        unsafe {
            let all: IMMDeviceEnumerator = CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)?;
            let out: IAudioClient = all.GetDefaultAudioEndpoint(eRender, eConsole)?.Activate(CLSCTX_ALL, None)?;
            let wave = WAVEFORMATEXTENSIBLE {
                Format: WAVEFORMATEX { wFormatTag: WAVE_FORMAT_EXTENSIBLE as u16, nChannels: 2, nSamplesPerSec: RATE as u32, nAvgBytesPerSec: RATE as u32 * 8, nBlockAlign: 8, wBitsPerSample: 32, cbSize: 22 },
                Samples: WAVEFORMATEXTENSIBLE_0 { wValidBitsPerSample: 32 }, dwChannelMask: 3, SubFormat: KSDATAFORMAT_SUBTYPE_IEEE_FLOAT,
            };
            out.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, AHEAD, 0, &raw const wave.Format, None)?;
            let clock: IAudioClock = out.GetService()?;
            let mut voice = Voice { to: out.GetService()?, speed: clock.GetFrequency()?.max(1), clock, room: out.GetBufferSize()?, out, sound: Box::new(reader::sound(video, &rest)?), left: vec![] };
            voice.feed()?;
            voice.out.Start()?;
            Ok(voice)
        }
    }

    /// Remplit l'avance ; après la fin, de silence, pour que l'heure continue.
    pub fn feed(&mut self) -> io::Result<()> {
        unsafe {
            let free = (self.room - self.out.GetCurrentPadding()?) as usize;
            if free < RATE as usize / 50 { return Ok(()); }
            while self.left.len() < free * 2 && let Some(more) = self.sound.next() { self.left.extend(more.unwrap_or_default()); } // un son abîmé n'arrête pas l'image
            self.left.resize(self.left.len().max(free * 2), 0.0);
            let to = std::slice::from_raw_parts_mut(self.to.GetBuffer(free as u32)?.cast::<f32>(), free * 2);
            to.copy_from_slice(&self.left[..free * 2]);
            self.left.drain(..free * 2);
            Ok(self.to.ReleaseBuffer(free as u32, 0)?)
        }
    }

    /// Ce qui a été entendu.
    pub fn heard(&self) -> io::Result<Duration> {
        let mut at = 0;
        unsafe { self.clock.GetPosition(&mut at, None)?; }
        Ok(Duration::from_secs_f64(at as f64 / self.speed as f64))
    }
}
impl Drop for Voice { fn drop(&mut self) { unsafe { let _ = self.out.Stop(); } } }
