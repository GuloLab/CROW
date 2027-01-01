//! Ce que le film, la lecture et l'export demandent tous à Media Foundation, et l'image que les deux derniers relisent.
use super::{device::Device, mf};
use std::{io, ops::Deref, path::Path, sync::Mutex};
use windows::{Win32::{Graphics::{Direct3D11::*, Dxgi::Common::*}, Media::MediaFoundation::*, System::Com::*}, core::{GUID, HSTRING, Result}};

/// Un seul encodeur s'ouvre ou se ferme à la fois : le pilote Intel fait planter tout le programme si deux le font ensemble.
pub static DRIVER: Mutex<()> = Mutex::new(());

/// Ce fil se sert de Media Foundation. À créer avant ses objets, pour n'être rendue qu'après eux ; ils ne quittent pas leur fil.
pub struct Session { com: bool }
impl Session {
    pub fn new() -> Result<Session> {
        let com = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) }.is_ok(); // refusé sur le fil d'interface, qui l'a déjà fait autrement
        if let Err(e) = unsafe { MFStartup(MF_VERSION, MFSTARTUP_FULL) } { if com { unsafe { CoUninitialize(); } } return Err(e); }
        Ok(Session { com })
    }
}
impl Drop for Session { fn drop(&mut self) { unsafe { let _ = MFShutdown(); if self.com { CoUninitialize(); } } } }

pub fn url(path: &Path) -> io::Result<HSTRING> { Ok(HSTRING::from(std::path::absolute(path)?.as_os_str())) }

pub fn kind(major: &GUID, sub: &GUID) -> io::Result<IMFMediaType> { unsafe { let t = MFCreateMediaType()?; t.SetGUID(&MF_MT_MAJOR_TYPE, major)?; t.SetGUID(&MF_MT_SUBTYPE, sub)?; Ok(t) } }
/// Une fonction de Windows a réussi sans rien rendre.
pub fn missing() -> io::Error { io::Error::other("Windows n'a rien rendu.") }

/// Octets d'un échantillon, mis bout à bout.
pub fn bytes<T>(sample: &IMFSample, read: impl FnOnce(&[u8]) -> T) -> io::Result<T> {
    unsafe {
        let buffer = sample.ConvertToContiguousBuffer()?;
        let (mut data, mut length) = (std::ptr::null_mut(), 0);
        buffer.Lock(&mut data, None, Some(&mut length))?;
        let read = read(std::slice::from_raw_parts(data, length as usize));
        buffer.Unlock()?;
        Ok(read)
    }
}

/// Carte graphique, pour une seule vidéo : rendue avec elle.
pub struct Gpu(Device);
impl Deref for Gpu { type Target = Device; fn deref(&self) -> &Device { &self.0 } }

#[derive(Clone, Copy, PartialEq)]
pub enum Use { /** Dessinée, puis lue par la carte. */ Drawn, /** Relue par le processeur. */ Read, /** Remplie par lui. */ Written }

impl Gpu {
    pub fn new() -> io::Result<Gpu> { Ok(Gpu(Device::new(D3D11_CREATE_DEVICE_VIDEO_SUPPORT)?)) }
    pub fn manager(&self) -> io::Result<IMFDXGIDeviceManager> { Ok(mf::manager(&self.d3d)?) }

    pub fn texture(&self, width: i32, height: i32, format: DXGI_FORMAT, used: Use) -> io::Result<ID3D11Texture2D> {
        let (usage, bind, access) = match used {
            Use::Drawn => (D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET.0 | D3D11_BIND_SHADER_RESOURCE.0, 0),
            Use::Read => (D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ.0),
            Use::Written => (D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_WRITE.0),
        };
        let about = D3D11_TEXTURE2D_DESC { Width: width as u32, Height: height as u32, MipLevels: 1, ArraySize: 1, Format: format, SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 }, Usage: usage, BindFlags: bind as u32, CPUAccessFlags: access as u32, MiscFlags: 0 };
        let mut texture = None;
        unsafe { self.d3d.CreateTexture2D(&about, None, Some(&mut texture))?; }
        texture.ok_or_else(missing)
    }

    /// Lignes d'une image `Use::Read` ou `Use::Written`. Le pas entre deux lignes est le second paramètre.
    pub fn lines<T>(&self, of: &ID3D11Texture2D, rows: i32, write: bool, act: impl FnOnce(&mut [u8], usize) -> T) -> io::Result<T> {
        unsafe {
            let mut map = D3D11_MAPPED_SUBRESOURCE::default();
            self.context.Map(of, 0, if write { D3D11_MAP_WRITE } else { D3D11_MAP_READ }, 0, Some(&mut map))?;
            let pitch = map.RowPitch as usize;
            let done = act(std::slice::from_raw_parts_mut(map.pData.cast(), pitch * rows as usize), pitch);
            self.context.Unmap(of, 0);
            Ok(done)
        }
    }
}
impl Drop for Gpu { fn drop(&mut self) { self.trim(); } } // sans quoi les textures attendraient le prochain ordre, qui ne viendra pas
