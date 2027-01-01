//! Fige les écrans par Windows.Graphics.Capture, avec BitBlt en repli. Garde le périphérique graphique et les écrans ouverts entre deux captures.
use super::screens;
use crate::frozen::{Desktop, Display, Screen};
use crate::names::TEST;
use crow_core::{Bitmap, PixelRect, hdr::HdrToSdr, log};
pub use crow_media::windows::device::{Device, item, texture};
use std::{collections::HashMap, sync::{Mutex, MutexGuard, PoisonError, mpsc}, time::Duration};
use windows::{
    Foundation::TypedEventHandler,
    Graphics::{Capture::*, DirectX::DirectXPixelFormat},
    Win32::{
        Foundation::*,
        Graphics::{Direct3D11::*, Gdi::*},
    },
    core::*,
};
pub use windows::core::Result;

/// À dire quand une capture échoue.
pub const FAILED: &str = crow_core::strings::CAPTURE_FAILED_TEXT;

const FIRST_FRAME: Duration = Duration::from_secs(1);

type Key = (isize, PixelRect);
#[derive(Default)]
struct Kept { device: Option<Device>, items: HashMap<Key, GraphicsCaptureItem> } // obtenir les écrans prend environ 35 ms (NFR-01)
unsafe impl Send for Kept {}

#[derive(Default)]
pub struct Capturer(Mutex<Kept>);

/// Un écran figé, et son accès s'il vient d'être obtenu.
type Frozen = (Screen, Option<GraphicsCaptureItem>);

fn key(d: &Display) -> Key { (d.handle, d.bounds) }
fn format(d: &Display) -> DirectXPixelFormat { if d.white.is_some() { DirectXPixelFormat::R16G16B16A16Float } else { DirectXPixelFormat::B8G8R8A8UIntNormalized } }

impl Capturer {
    fn lock(&self) -> MutexGuard<'_, Kept> { self.0.lock().unwrap_or_else(PoisonError::into_inner) }

    /// Crée le périphérique et prépare une session par écran, sans prendre d'image : le premier appui en est raccourci (P-02).
    pub fn prepare(&self) -> Result<()> {
        if TEST.is_some() { return Ok(()); }
        let mut kept = self.lock();
        let device = kept.device()?;
        for d in screens::all() {
            let item = item(d.handle, false)?;
            let pool = Direct3D11CaptureFramePool::CreateFreeThreaded(&device.winrt, format(&d), 1, item.Size()?)?;
            let session = pool.CreateCaptureSession(&item)?;
            session.Close()?;
            pool.Close()?;
            kept.items.insert(key(&d), item);
        }
        Ok(())
    }

    /// Fige tous les écrans, ou ceux qui sont donnés ; bloque jusqu'à la dernière image. Un écran débranché depuis sa lecture est absent du résultat.
    pub fn freeze(&self, displays: &[Display]) -> Result<Desktop> {
        if TEST.is_some() { return Ok(Desktop(displays.iter().map(super::fake::screen).collect())); }
        let mut kept = self.lock();
        let device = match kept.device() { Ok(d) => Some(d), Err(e) => { log::error("Périphérique graphique", &e); None } };
        kept.items.retain(|k, _| displays.iter().any(|d| key(d) == *k));
        let items = &kept.items;
        let all: Vec<Result<Option<Frozen>>> = std::thread::scope(|s| {
            let each: Vec<_> = displays.iter().map(|d| { let device = device.as_ref(); s.spawn(move || freeze_one(d, device, items.get(&key(d)))) }).collect();
            each.into_iter().map(|t| t.join().unwrap_or_else(|_| Err(E_FAIL.into()))).collect()
        });
        if let Some(d) = &device { unsafe { d.context.Flush(); } } // sans quoi les textures libérées restent en mémoire jusqu'à la capture suivante
        let (mut screens, mut first) = (vec![], None);
        for (display, one) in displays.iter().zip(all) {
            match one {
                Ok(Some((screen, item))) => { screens.push(screen); if let Some(item) = item { kept.items.insert(key(display), item); } }
                Ok(None) => {}
                Err(e) => { log::error("Capture d'un écran", &e); first.get_or_insert(e); }
            }
        }
        if screens.is_empty() { Err(first.unwrap_or_else(|| E_FAIL.into())) } else { Ok(Desktop(screens)) }
    }

    /// Une fenêtre seule et entière, même recouverte (CAP-17). Ses coins arrondis restent transparents.
    pub fn window(&self, handle: isize) -> Result<Bitmap> {
        if TEST.is_some() { return self.zone(super::snapshot::bounds(handle).unwrap_or_default()); }
        let mut kept = self.lock();
        let device = kept.device()?;
        let item = item(handle, true)?;
        // 8 bits même sur un écran HDR : seul un contenu HDR dans la fenêtre y perdrait ses hautes lumières.
        shoot(&device, &item, DirectXPixelFormat::B8G8R8A8UIntNormalized, |bytes, pitch, width, height| {
            let mut out = Vec::with_capacity(width as usize * height as usize);
            for y in 0..height as usize {
                out.extend(bytes[y * pitch..][..width as usize * 4].as_chunks::<4>().0.iter().map(|p| {
                    let a = p[3] as u32;
                    let c = |v: u8| (v as u32 * 255 + a / 2).checked_div(a).unwrap_or(0).min(255);
                    a << 24 | c(p[2]) << 16 | c(p[1]) << 8 | c(p[0])
                }));
            }
            Ok(Bitmap::from_pixels(&out, width))
        })
    }

    /// Cette zone telle qu'elle est maintenant.
    pub fn zone(&self, zone: PixelRect) -> Result<Bitmap> {
        let displays: Vec<_> = screens::all().into_iter().filter(|d| !d.bounds.intersect(zone).is_empty()).collect();
        self.freeze(&displays)?.crop(zone).ok_or_else(|| E_FAIL.into())
    }

    /// Windows retire lui-même les barres de CROW de ses images.
    pub fn keep_all(&self, _on: bool) {}

    /// Rend la mémoire graphique et garde le périphérique : le recréer ralentirait la capture suivante d'environ 18 ms.
    pub fn release(&self) { if let Some(d) = &self.lock().device { d.trim(); } }
}

impl Kept {
    fn device(&mut self) -> Result<Device> {
        if let Some(d) = &self.device && unsafe { d.d3d.GetDeviceRemovedReason() }.is_ok() { return Ok(d.clone()); }
        self.device = None; // pilote mis à jour ou carte réinitialisée
        self.items.clear();
        Ok(self.device.insert(Device::new(D3D11_CREATE_DEVICE_FLAG(0))?).clone())
    }
}

/// Rend aussi l'écran ouvert pour cette image, à garder pour la suivante.
fn freeze_one(d: &Display, device: Option<&Device>, known: Option<&GraphicsCaptureItem>) -> Result<Option<(Screen, Option<GraphicsCaptureItem>)>> {
    if let Some(device) = device {
        if let Some(known) = known {
            match wgc(device, d, known) { Ok(pixels) => return Ok(Some((Screen { display: d.clone(), pixels }, None))), Err(e) => log::error("Écran gardé devenu inutilisable, redemandé", &e) }
        }
        match item(d.handle, false).and_then(|item| Ok((wgc(device, d, &item)?, item))) {
            Ok((pixels, item)) => return Ok(Some((Screen { display: d.clone(), pixels }, Some(item)))),
            Err(e) => log::error("Capture WGC, repli sur BitBlt", &e),
        }
    }
    if !screens::is_current(d) { return Ok(None); }
    Ok(Some((Screen { display: d.clone(), pixels: bit_blt(d.bounds)? }, None)))
}

fn wgc(device: &Device, d: &Display, item: &GraphicsCaptureItem) -> Result<Vec<u32>> {
    let (w, h) = (d.bounds.width as usize, d.bounds.height as usize);
    shoot(device, item, format(d), |bytes, pitch, width, height| {
        if (width, height) != (d.bounds.width, d.bounds.height) { return Err(E_FAIL.into()); } // taille d'écran modifiée
        let mut out = vec![0u32; w * h];
        if let Some(white) = d.white {
            let convert = HdrToSdr::new(white);
            let rows = h.div_ceil(12);
            std::thread::scope(|t| for (i, part) in out.chunks_mut(rows * w).enumerate() {
                let convert = &convert;
                t.spawn(move || for (y, row) in part.chunks_mut(w).enumerate() {
                    let line = bytes[(i * rows + y) * pitch..][..w * 8].as_chunks::<2>().0;
                    convert.convert(&line.iter().map(|v| u16::from_le_bytes(*v)).collect::<Vec<_>>(), row);
                });
            });
        } else {
            for (y, row) in out.chunks_mut(w).enumerate() { for (to, p) in row.iter_mut().zip(bytes[y * pitch..].as_chunks::<4>().0) { *to = u32::from_le_bytes(*p) | 0xFF000000; } }
        }
        Ok(out)
    })
}

/// Une seule image, sans le pointeur, lue par la fonction donnée : octets, longueur d'une ligne, largeur et hauteur du contenu.
fn shoot<T>(device: &Device, item: &GraphicsCaptureItem, format: DirectXPixelFormat, read: impl FnOnce(&[u8], usize, i32, i32) -> Result<T>) -> Result<T> {
    let pool = Direct3D11CaptureFramePool::CreateFreeThreaded(&device.winrt, format, 1, item.Size()?)?;
    let session = pool.CreateCaptureSession(item)?;
    session.SetIsCursorCaptureEnabled(false)?;
    let _ = session.SetIsBorderRequired(false); // refusé avant Windows 11
    let (arrived, wait) = mpsc::channel();
    pool.FrameArrived(&TypedEventHandler::new(move |_, _| { let _ = arrived.send(()); Ok(()) }))?;
    session.StartCapture()?;
    let result = wait.recv_timeout(FIRST_FRAME).map_err(|_| Error::from_hresult(E_FAIL)).and_then(|()| {
        let frame = pool.TryGetNextFrame()?;
        let size = frame.ContentSize()?;
        unsafe {
            let texture = texture(&frame)?;
            let mut desc = D3D11_TEXTURE2D_DESC::default();
            texture.GetDesc(&mut desc);
            (desc.Usage, desc.BindFlags, desc.CPUAccessFlags, desc.MiscFlags) = (D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ.0 as u32, 0);
            let mut staging = None;
            device.d3d.CreateTexture2D(&desc, None, Some(&mut staging))?;
            let staging = staging.ok_or_else(|| Error::from_hresult(E_FAIL))?;
            device.context.CopyResource(&staging, &texture);
            let mut map = D3D11_MAPPED_SUBRESOURCE::default();
            device.context.Map(&staging, 0, D3D11_MAP_READ, 0, Some(&mut map))?;
            let bytes = std::slice::from_raw_parts(map.pData as *const u8, map.RowPitch as usize * desc.Height as usize);
            let result = read(bytes, map.RowPitch as usize, size.Width.min(desc.Width as i32), size.Height.min(desc.Height as i32));
            device.context.Unmap(&staging, 0);
            result
        }
    });
    let _ = session.Close();
    let _ = pool.Close();
    result
}

/// Copie simple du bureau : couleurs exactes en SDR, contenu HDR délavé (P-03).
pub fn bit_blt(bounds: PixelRect) -> Result<Vec<u32>> {
    unsafe {
        let mut dib = super::surface::Dib::new(bounds.width, bounds.height).ok_or_else(Error::from_thread)?;
        let desktop = GetDC(None);
        let copied = BitBlt(dib.dc, 0, 0, bounds.width, bounds.height, Some(desktop), bounds.x, bounds.y, SRCCOPY);
        let _ = GdiFlush();
        ReleaseDC(None, desktop);
        copied?;
        Ok(dib.pixels().iter().map(|p| p | 0xFF000000).collect())
    }
}
