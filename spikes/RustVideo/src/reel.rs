//! Vrai écran et vrai son. Compilé, JAMAIS lancé pendant R-3 : à essayer par l'utilisateur, au moment de son choix.
use crate::{dessin::Dessin, son::{CADENCE, Piste}};
use std::sync::{Arc, atomic::{AtomicBool, AtomicU64, Ordering::Relaxed}};
use std::time::Duration;
use windows::Foundation::{TimeSpan, TypedEventHandler};
use windows::Graphics::{Capture::*, DirectX::{Direct3D11::IDirect3DDevice, DirectXPixelFormat}};
use windows::Win32::Foundation::POINT;
use windows::Win32::Graphics::{Direct3D11::{ID3D11Device, ID3D11Texture2D}, Dxgi::IDXGIDevice, Gdi::*};
use windows::Win32::Media::{Audio::*, Multimedia::WAVE_FORMAT_IEEE_FLOAT};
use windows::Win32::System::{Com::*, WinRT::{Direct3D11::*, Graphics::Capture::IGraphicsCaptureItemInterop}};
use windows::core::*;

/// Écran principal.
pub fn ecran() -> Result<GraphicsCaptureItem> {
    unsafe { factory::<GraphicsCaptureItem, IGraphicsCaptureItemInterop>()?.CreateForMonitor(MonitorFromPoint(POINT::default(), MONITOR_DEFAULTTOPRIMARY)) }
}

/// Filme tant que l'objet rendu existe. Écran HDR non traité ici : l'image arrive en 8 bits.
pub fn filme(ecran: &GraphicsCaptureItem, device: &ID3D11Device, dessin: Arc<Dessin>, recues: Arc<AtomicU64>) -> Result<Capture> {
    let winrt: IDirect3DDevice = unsafe { CreateDirect3D11DeviceFromDXGIDevice(&device.cast::<IDXGIDevice>()?)? }.cast()?;
    let bassin = Direct3D11CaptureFramePool::CreateFreeThreaded(&winrt, DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, ecran.Size()?)?;
    let session = bassin.CreateCaptureSession(ecran)?;
    session.SetIsBorderRequired(false)?;
    session.SetMinUpdateInterval(TimeSpan { duration: 100_000 })?; // 10 ms : à 16, une image sur six était répétée (P-05)
    bassin.FrameArrived(&TypedEventHandler::new(move |bassin: Ref<Direct3D11CaptureFramePool>, _| {
        let image = bassin.ok()?.TryGetNextFrame()?;
        let texture: ID3D11Texture2D = unsafe { image.Surface()?.cast::<IDirect3DDxgiInterfaceAccess>()?.GetInterface()? };
        dessin.garde(&texture);
        recues.fetch_add(1, Relaxed);
        image.Close()
    }))?;
    session.StartCapture()?;
    Ok(Capture(session, bassin))
}

pub struct Capture(GraphicsCaptureSession, Direct3D11CaptureFramePool);
impl Drop for Capture { fn drop(&mut self) { let _ = (self.0.Close(), self.1.Close()); } }

/// Son de l'ordinateur, ou micro. Un périphérique absent ou débranché donne du silence, puis est rouvert.
pub fn ecoute(piste: &Piste, depart: i64, micro: bool, arret: &AtomicBool) {
    unsafe { let _ = CoInitializeEx(None, COINIT_MULTITHREADED); }
    while !arret.load(Relaxed) {
        if let Err(e) = ecoute_un(piste, depart, micro, arret) { println!("{} : {e}", if micro { "Micro" } else { "Son" }); std::thread::sleep(Duration::from_millis(500)); }
    }
}

fn ecoute_un(piste: &Piste, depart: i64, micro: bool, arret: &AtomicBool) -> Result<()> {
    unsafe {
        let peripheriques: IMMDeviceEnumerator = CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)?;
        let client: IAudioClient = peripheriques.GetDefaultAudioEndpoint(if micro { eCapture } else { eRender }, eConsole)?.Activate(CLSCTX_ALL, None)?;
        let format = WAVEFORMATEX { wFormatTag: WAVE_FORMAT_IEEE_FLOAT as u16, nChannels: 2, nSamplesPerSec: CADENCE as u32, nAvgBytesPerSec: CADENCE as u32 * 8, nBlockAlign: 8, wBitsPerSample: 32, cbSize: 0 };
        // Windows convertit lui-même la cadence et les canaux : un son 5.1 garde sa voie centrale.
        let options = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY | if micro { 0 } else { AUDCLNT_STREAMFLAGS_LOOPBACK };
        client.Initialize(AUDCLNT_SHAREMODE_SHARED, options, 2_000_000, 0, &format, None)?;
        let capture: IAudioCaptureClient = client.GetService()?;
        client.Start()?;
        while !arret.load(Relaxed) {
            while capture.GetNextPacketSize()? > 0 {
                let (mut p, mut n, mut etat, mut heure) = (std::ptr::null_mut(), 0, 0, 0);
                capture.GetBuffer(&mut p, &mut n, &mut etat, None, Some(&mut heure))?;
                let bloc = std::slice::from_raw_parts(p as *const f32, n as usize * 2);
                piste.place(bloc, (heure as i64 - depart) as f64 * CADENCE as f64 / 1e7, etat & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 != 0);
                capture.ReleaseBuffer(n)?;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        client.Stop()
    }
}
