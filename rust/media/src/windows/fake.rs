//! Ce que les essais filment à la place du vrai écran, du vrai son et de la vraie webcam : des images numérotées, un bip et un éclair ensemble toutes les deux secondes.
use super::{Timer, compositor::{Brush, SHADERS, pass}, device::Device, now};
use crate::{TICKS_PER_SECOND, recording::{Place, Recorder}, sound_track::{RATE, SoundState}, webcam::Webcam};
use std::{f64::consts::TAU, io, sync::atomic::{AtomicBool, Ordering::Relaxed}, thread, time::Duration};
use windows::{Win32::Graphics::Direct3D11::*, core::*};

/// Entre deux éclairs, et deux bips.
pub const BEAT: i64 = 2 * TICKS_PER_SECOND;
const SHORT: i64 = TICKS_PER_SECOND / 20;
/// Images par seconde du faux écran.
pub const RATE_OF_SCREEN: i64 = 60;

pub(crate) struct Screen { device: Device, brush: Brush, shader: ID3D11PixelShader }

impl Screen {
    pub fn new(device: &Device) -> Result<Screen> {
        let shaders = format!("{SHADERS}\n{}", include_str!("fake.hlsl"));
        Ok(Screen { device: device.clone(), brush: Brush::new(device)?, shader: Brush::shader(device, &shaders, s!("Fake"))? })
    }

    /// L'image de cet instant, et l'instant où elle a changé.
    pub fn draw(&self, target: &ID3D11RenderTargetView, width: i32, height: i32, time: i64) -> i64 {
        let number = time * RATE_OF_SCREEN / TICKS_PER_SECOND;
        let since = number * TICKS_PER_SECOND / RATE_OF_SCREEN;
        let about = [number as u32 & 0xFFFFF, (since % BEAT < SHORT) as u32, number as u32 * 4 % 22_000, 0];
        self.device.alone(|c| {
            self.brush.start(c);
            self.brush.set(c, about.map(f32::from_bits));
            pass(c, &self.shader, None, target, Place { x: 0.0, y: 0.0, width: width as f32, height: height as f32 });
        });
        since
    }

    /// Jusqu'à la prochaine image, comme un écran.
    pub fn wait(timer: &Timer) {
        let t = now();
        let next = (t * RATE_OF_SCREEN / TICKS_PER_SECOND + 1) * TICKS_PER_SECOND / RATE_OF_SCREEN + 1;
        timer.wait(Duration::from_nanos((next - t).max(0) as u64 * 100));
    }
}

/// L'horloge d'un vrai micro dérive : celle-ci avance de cent millionièmes, et les heures qu'elle donne tremblent d'une demi-milliseconde.
pub(super) fn sound(state: &SoundState, recorder: &Recorder, over: &AtomicBool) {
    const BLOCK: i64 = 480;
    let rate = RATE as f64 * (1.0 + 100.0 / 1e6);
    let (timer, start, mut first, mut seed) = (Timer::new(), now(), 0i64, 1u32);
    let at = |sample: i64| start + (sample as f64 * 1e7 / rate) as i64;
    state.opened(true);
    while !over.load(Relaxed) {
        timer.wait(Duration::from_nanos((at(first + BLOCK) - now()).max(0) as u64 * 100)); // un bloc n'est livré qu'une fois rempli
        let block: Vec<f32> = (first..first + BLOCK).flat_map(|i| {
            let t = at(i) % BEAT;
            [if t < SHORT { (TAU * 1000.0 * t as f64 / 1e7).sin() as f32 * 0.25 } else { 0.0 }; 2]
        }).collect();
        seed = seed.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
        let heard = at(first) + (seed as f64 / u32::MAX as f64 * 10_000.0) as i64 - 5_000;
        state.heard(&block, recorder.clock().at(heard), false);
        first += BLOCK;
    }
}

/// Fausse webcam : un disque clair qui va et vient sur un fond bleu, 640 × 360.
pub fn webcam(camera: &Webcam) -> io::Result<()> {
    const WIDTH: i32 = 640;
    const HEIGHT: i32 = 360;
    while !camera.is_closed() {
        let x = WIDTH / 2 + ((now() as f64 / 1e7 * TAU / 4.0).sin() * 160.0) as i32;
        camera.put(WIDTH, HEIGHT, |to| for (i, p) in to.as_chunks_mut::<4>().0.iter_mut().enumerate() {
            let (dx, dy) = (i as i32 % WIDTH - x, i as i32 / WIDTH - HEIGHT / 2);
            *p = if dx * dx + dy * dy < 90 * 90 { [170, 200, 235, 255] } else { [150, 90, 40, 255] };
        });
        thread::sleep(Duration::from_millis(33));
    }
    Ok(())
}
