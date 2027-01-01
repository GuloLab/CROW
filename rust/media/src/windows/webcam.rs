//! Webcam, par MediaCapture : la lumière de l'appareil s'éteint dès qu'elle est fermée.
use crate::webcam::{Webcam, penalty};
use crow_core::log;
use std::{sync::{Arc, Mutex}, thread, time::Duration};
use windows::{
    Devices::Enumeration::*, Foundation::TypedEventHandler, Graphics::Imaging::*,
    Media::{Capture::{Frames::*, *}, MediaProperties::MediaEncodingSubtypes},
    Win32::{Foundation::{E_ACCESSDENIED, E_FAIL}, System::{Com::*, WinRT::IMemoryBufferByteAccess}},
    core::*,
};

/// Identifiant et nom. Les vraies d'abord : la première sert de choix par défaut, et Windows ajoute parfois une caméra virtuelle. N'en allume aucune.
/// À appeler hors du fil d'interface.
pub fn all() -> Vec<(String, String)> {
    let read = || -> Result<Vec<_>> {
        let mut all = DeviceInformation::FindAllAsyncDeviceClass(DeviceClass::VideoCapture)?.join()?.into_iter().map(|d| Ok((d.Id()?.to_string_lossy(), d.Name()?.to_string_lossy()))).collect::<Result<Vec<_>>>()?;
        all.sort_by_key(|(id, _)| id.to_ascii_uppercase().contains("#SWD#"));
        Ok(all)
    };
    read().unwrap_or_else(|e| { log::error("Liste des webcams", &e); vec![] }) // service de Windows arrêté : comme s'il n'y en avait pas
}

/// Allume cette webcam, ou la première si elle manque. Perdue, elle est redemandée. `test` : une image fabriquée, rien n'est allumé.
pub fn open(id: Option<String>, test: bool) -> Arc<Webcam> {
    if test { return Webcam::open(|camera| super::fake::webcam(camera)); }
    let mut told = false;
    Webcam::open(move |camera| {
        let _ = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };
        let done = film(camera, id.as_deref());
        if let Err(e) = &done && !camera.is_closed() && !std::mem::replace(&mut told, true) { log::info_numbers("Webcam", &[e.code().0 as i64]); } // une fois, pas à chaque essai
        unsafe { CoUninitialize() };
        done.map_err(super::mf::io)
    })
}

fn refused(why: &str) -> Error { Error::new(E_FAIL, why) }

/// Ce qui se ferme même en cas d'erreur.
struct Opened(MediaCapture);
impl Drop for Opened { fn drop(&mut self) { let _ = self.0.Close(); } }

/// Jusqu'à la fermeture. En échec si l'appareil manque ou ne répond plus.
fn film(camera: &Arc<Webcam>, id: Option<&str>) -> Result<()> {
    let all = all();
    let Some((device, _)) = all.iter().find(|d| Some(&*d.0) == id).or(all.first()) else { return Err(refused("aucune webcam")) };
    let (capture, mine) = match start(device, MediaCaptureSharingMode::ExclusiveControl) {
        Ok(c) => (c, true),
        Err(e) if e.code() == E_ACCESSDENIED => return Err(e),
        Err(_) => (start(device, MediaCaptureSharingMode::SharedReadOnly)?, false), // un autre programme la règle : elle est seulement regardée
    };
    // Une webcam de reconnaissance faciale a aussi un capteur infrarouge.
    let source = capture.0.FrameSources()?.into_iter().filter_map(|s| s.Value().ok()).find(|s| s.Info().and_then(|i| i.SourceKind()).is_ok_and(|k| k == MediaFrameSourceKind::Color)).ok_or_else(|| refused("aucun capteur"))?;
    if mine && let Some(format) = best(&source)? { source.SetFormatAsync(&format)?.join()?; }
    let failure = Arc::new(Mutex::new(None));
    let failed = failure.clone();
    capture.0.Failed(&MediaCaptureFailedEventHandler::new(move |_, e| { *failed.lock().unwrap() = Some(HRESULT(e.ok()?.Code()? as i32)); Ok(()) }))?;
    let reader = capture.0.CreateFrameReaderWithSubtypeAsync(&source, &MediaEncodingSubtypes::Bgra8()?)?.join()?;
    reader.SetAcquisitionMode(MediaFrameReaderAcquisitionMode::Realtime)?; // la plus récente, quitte à en perdre
    let mine = camera.clone();
    reader.FrameArrived(&TypedEventHandler::new(move |reader: Ref<MediaFrameReader>, _| {
        let frame = reader.ok()?.TryAcquireLatestFrame()?;
        let bitmap = frame.VideoMediaFrame()?.SoftwareBitmap()?;
        if bitmap.BitmapPixelFormat()? == BitmapPixelFormat::Bgra8 { put(&bitmap, &mine)?; }
        let _ = bitmap.Close();
        frame.Close()
    }))?;
    let status = reader.StartAsync()?.join()?;
    if status != MediaFrameReaderStartStatus::Success { return Err(refused("webcam refusée")); }
    let watch = || loop {
        if camera.is_closed() { return Ok(()); }
        if let Some(code) = *failure.lock().unwrap() { return Err(code.into()); }
        if camera.is_frozen() { return Err(refused("webcam sans image")); }
        thread::sleep(Duration::from_millis(50));
    };
    let done = watch();
    if let Ok(stopping) = reader.StopAsync() { let _ = stopping.join(); }
    let _ = reader.Close();
    done
}

fn start(device: &str, sharing: MediaCaptureSharingMode) -> Result<Opened> {
    let capture = Opened(MediaCapture::new()?);
    let settings = MediaCaptureInitializationSettings::new()?;
    settings.SetVideoDeviceId(&device.into())?;
    settings.SetStreamingCaptureMode(StreamingCaptureMode::Video)?;
    settings.SetSharingMode(sharing)?;
    settings.SetMemoryPreference(MediaCaptureMemoryPreference::Cpu)?;
    capture.0.InitializeWithSettingsAsync(&settings)?.join()?;
    Ok(capture)
}

fn best(source: &MediaFrameSource) -> Result<Option<MediaFrameFormat>> {
    let score = |f: &MediaFrameFormat| -> Option<f64> {
        let (picture, rate) = (f.VideoFormat().ok()?, f.FrameRate().ok()?);
        let (w, h, d) = (picture.Width().ok()?, picture.Height().ok()?, rate.Denominator().ok()?);
        (w > 0 && h > 0 && d > 0).then_some(penalty(w as i32, h as i32, rate.Numerator().ok()? as f64 / d as f64))
    };
    Ok(source.SupportedFormats()?.into_iter().filter_map(|f| Some((score(&f)?, f))).min_by(|a, b| a.0.total_cmp(&b.0)).map(|f| f.1))
}

fn put(bitmap: &SoftwareBitmap, camera: &Webcam) -> Result<()> {
    let buffer = bitmap.LockBuffer(BitmapBufferAccessMode::Read)?;
    let plane = buffer.GetPlaneDescription(0)?;
    let reference = buffer.CreateReference()?;
    let (row, width, height) = (plane.Width as usize * 4, plane.Width.max(0), plane.Height.max(0));
    let (mut data, mut length) = (std::ptr::null_mut(), 0);
    unsafe { reference.cast::<IMemoryBufferByteAccess>()?.GetBuffer(&mut data, &mut length)? };
    if plane.StartIndex < 0 || plane.Stride < row as i32 || height == 0 || plane.StartIndex as usize + plane.Stride as usize * (height as usize - 1) + row > length as usize { return Err(refused("image de webcam")); }
    let bytes = unsafe { std::slice::from_raw_parts(data, length as usize) };
    camera.put(width, height, |to| for (y, to) in to.chunks_exact_mut(row).enumerate() { to.copy_from_slice(&bytes[plane.StartIndex as usize + y * plane.Stride as usize..][..row]); });
    let _ = reference.Close();
    buffer.Close()
}
