//! Écrans, et leur image figée par Windows.Graphics.Capture. Repris de Displays.cs, ScreenCapturer.cs et HdrToSdr.cs.
use std::{collections::HashMap, mem::size_of, sync::mpsc, time::Duration};
use windows::{
    Foundation::TypedEventHandler,
    Graphics::{Capture::*, DirectX::{Direct3D11::IDirect3DDevice, DirectXPixelFormat}},
    Win32::{
        Devices::Display::*, Foundation::*,
        Graphics::{Direct3D::D3D_DRIVER_TYPE_HARDWARE, Direct3D11::*, Dxgi::*, Gdi::*},
        System::WinRT::{Direct3D11::*, Graphics::Capture::IGraphicsCaptureItemInterop},
        UI::HiDpi::*,
    },
    core::*,
};

#[derive(Clone, Debug)]
pub struct Screen { pub handle: isize, pub name: String, pub x: i32, pub y: i32, pub w: i32, pub h: i32, pub scale: f64, pub white: Option<f32> } // white : blanc SDR en scRGB, présent en HDR

pub fn all() -> Vec<Screen> {
    unsafe extern "system" fn each(monitor: HMONITOR, _: HDC, _: *mut RECT, to: LPARAM) -> BOOL {
        unsafe { (*(to.0 as *mut Vec<HMONITOR>)).push(monitor) };
        true.into()
    }
    let mut found: Vec<HMONITOR> = vec![];
    let colors = unsafe { let _ = EnumDisplayMonitors(None, None, Some(each), LPARAM(&raw mut found as isize)); colors() };
    found.into_iter().filter_map(|m| unsafe {
        let mut info = MONITORINFOEXW::default();
        info.monitorInfo.cbSize = size_of::<MONITORINFOEXW>() as u32;
        if !GetMonitorInfoW(m, &raw mut info as *mut MONITORINFO).as_bool() { return None; } // débranché entre-temps
        let (r, name) = (info.monitorInfo.rcMonitor, text(&info.szDevice));
        let (mut dpi, mut _y) = (96, 96);
        GetDpiForMonitor(m, MDT_EFFECTIVE_DPI, &mut dpi, &mut _y).ok()?;
        Some(Screen { handle: m.0 as isize, white: colors.get(&name).copied().flatten(), name, x: r.left, y: r.top, w: r.right - r.left, h: r.bottom - r.top, scale: dpi as f64 / 96.0 })
    }).collect()
}

fn text(s: &[u16]) -> String { String::from_utf16_lossy(&s[..s.iter().position(|c| *c == 0).unwrap_or(s.len())]) }

/// DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2, que la crate `windows` ne connaît pas encore ; mode 2 : HDR.
#[repr(C)]
#[derive(Default)]
struct ColorInfo2 { header: DISPLAYCONFIG_DEVICE_INFO_HEADER, value: u32, encoding: i32, bits: u32, mode: i32 }

unsafe fn colors() -> HashMap<String, Option<f32>> {
    let mut found = HashMap::new();
    unsafe {
        let (mut np, mut nm) = (0, 0);
        if GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &mut np, &mut nm) != ERROR_SUCCESS { return found; }
        let (mut paths, mut modes) = (vec![DISPLAYCONFIG_PATH_INFO::default(); np as usize], vec![DISPLAYCONFIG_MODE_INFO::default(); nm as usize]);
        if QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &mut np, paths.as_mut_ptr(), &mut nm, modes.as_mut_ptr(), None) != ERROR_SUCCESS { return found; }
        let head = |kind, size: usize, adapter, id| DISPLAYCONFIG_DEVICE_INFO_HEADER { r#type: kind, size: size as u32, adapterId: adapter, id };
        for p in &paths[..np as usize] {
            let mut name = DISPLAYCONFIG_SOURCE_DEVICE_NAME { header: head(DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, size_of::<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(), p.sourceInfo.adapterId, p.sourceInfo.id), ..Default::default() };
            if DisplayConfigGetDeviceInfo(&mut name.header) != 0 { continue; }
            let mut mode = ColorInfo2 { header: head(DISPLAYCONFIG_DEVICE_INFO_TYPE(15), size_of::<ColorInfo2>(), p.targetInfo.adapterId, p.targetInfo.id), ..Default::default() };
            let hdr = DisplayConfigGetDeviceInfo(&mut mode.header) == 0 && mode.mode == 2;
            let mut white = DISPLAYCONFIG_SDR_WHITE_LEVEL { header: head(DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL, size_of::<DISPLAYCONFIG_SDR_WHITE_LEVEL>(), p.targetInfo.adapterId, p.targetInfo.id), ..Default::default() };
            let known = DisplayConfigGetDeviceInfo(&mut white.header) == 0 && white.SDRWhiteLevel > 0;
            found.entry(text(&name.viewGdiDeviceName)).or_insert(hdr.then_some(if known { white.SDRWhiteLevel as f32 / 1000.0 } else { 1.0 }));
        }
    }
    found
}

pub struct Capturer { device: ID3D11Device, context: ID3D11DeviceContext, winrt: IDirect3DDevice, items: HashMap<isize, GraphicsCaptureItem> }
unsafe impl Send for Capturer {}
unsafe impl Sync for Capturer {} // périphérique mis en mode plusieurs fils

impl Capturer {
    /// Périphérique et écrans préparés, sans prendre d'image : le premier appui en est raccourci.
    pub fn new(screens: &[Screen]) -> Result<Self> {
        unsafe {
            let (mut device, mut context) = (None, None);
            D3D11CreateDevice(None, D3D_DRIVER_TYPE_HARDWARE, HMODULE::default(), D3D11_CREATE_DEVICE_BGRA_SUPPORT, None, D3D11_SDK_VERSION, Some(&mut device), None, Some(&mut context))?;
            let (device, context) = (device.unwrap(), context.unwrap());
            let _ = device.cast::<ID3D11Multithread>()?.SetMultithreadProtected(true);
            let winrt: IDirect3DDevice = CreateDirect3D11DeviceFromDXGIDevice(&device.cast::<IDXGIDevice>()?)?.cast()?;
            let interop = factory::<GraphicsCaptureItem, IGraphicsCaptureItemInterop>()?;
            let mut items = HashMap::new();
            for s in screens {
                let item: GraphicsCaptureItem = interop.CreateForMonitor(HMONITOR(s.handle as _))?;
                let pool = Direct3D11CaptureFramePool::CreateFreeThreaded(&winrt, Self::format(s), 1, item.Size()?)?;
                let session = pool.CreateCaptureSession(&item)?;
                session.Close()?;
                pool.Close()?;
                items.insert(s.handle, item);
            }
            Ok(Self { device, context, winrt, items })
        }
    }

    fn format(s: &Screen) -> DirectXPixelFormat { if s.white.is_some() { DirectXPixelFormat::R16G16B16A16Float } else { DirectXPixelFormat::B8G8R8A8UIntNormalized } }

    /// Image BGRA opaque de l'écran.
    pub fn freeze(&self, s: &Screen) -> Result<Vec<u32>> {
        let item = &self.items[&s.handle];
        let pool = Direct3D11CaptureFramePool::CreateFreeThreaded(&self.winrt, Self::format(s), 1, item.Size()?)?;
        let session = pool.CreateCaptureSession(item)?;
        session.SetIsCursorCaptureEnabled(false)?;
        session.SetIsBorderRequired(false)?;
        let (arrived, wait) = mpsc::channel();
        pool.FrameArrived(&TypedEventHandler::new(move |_, _| { let _ = arrived.send(()); Ok(()) }))?;
        session.StartCapture()?;
        wait.recv_timeout(Duration::from_secs(1)).map_err(|_| Error::from_hresult(E_FAIL))?;
        let frame = pool.TryGetNextFrame()?;
        let mut out = vec![0u32; (s.w * s.h) as usize];
        unsafe {
            let texture: ID3D11Texture2D = frame.Surface()?.cast::<IDirect3DDxgiInterfaceAccess>()?.GetInterface()?;
            let mut desc = D3D11_TEXTURE2D_DESC::default();
            texture.GetDesc(&mut desc);
            (desc.Usage, desc.BindFlags, desc.CPUAccessFlags, desc.MiscFlags) = (D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ.0 as u32, 0);
            let mut staging = None;
            self.device.CreateTexture2D(&desc, None, Some(&mut staging))?;
            let staging = staging.unwrap();
            self.context.CopyResource(&staging, &texture);
            let mut map = D3D11_MAPPED_SUBRESOURCE::default();
            self.context.Map(&staging, 0, D3D11_MAP_READ, 0, Some(&mut map))?;
            let (from, pitch, w) = (map.pData as usize, map.RowPitch as usize, s.w as usize);
            if let Some(white) = s.white {
                let convert = Hdr::new(white);
                let rows = (s.h as usize).div_ceil(12);
                std::thread::scope(|t| for (i, part) in out.chunks_mut(rows * w).enumerate() {
                    let convert = &convert;
                    t.spawn(move || for (y, row) in part.chunks_mut(w).enumerate() {
                        convert.row(std::slice::from_raw_parts((from + (i * rows + y) * pitch) as *const [u16; 4], w), row);
                    });
                });
            } else {
                for (y, row) in out.chunks_mut(w).enumerate() { row.copy_from_slice(std::slice::from_raw_parts((from + y * pitch) as *const u32, w)); }
            }
            self.context.Unmap(&staging, 0);
        }
        session.Close()?;
        pool.Close()?;
        Ok(out)
    }

    /// Rend la mémoire du pilote et garde le périphérique.
    pub fn trim(&self) {
        unsafe {
            self.context.ClearState();
            self.context.Flush();
            if let Ok(d) = self.device.cast::<IDXGIDevice3>() { d.Trim(); }
        }
    }
}

/// scRGB flottant vers sRGB 8 bits : le blanc SDR devient 255, et au-delà la teinte est gardée.
pub struct Hdr { white: f32, limit: i16, table: Vec<u8> }
impl Hdr {
    pub fn new(white: f32) -> Self {
        let table = (0..65536u32).map(|i| if i <= 0x7FFF { encode(half(i as u16) / white) } else { 0 }).collect();
        let limit = (0..0x7C00u16).take_while(|i| half(*i) <= white).last().unwrap_or(0) as i16;
        Self { white, limit, table }
    }
    fn row(&self, from: &[[u16; 4]], to: &mut [u32]) {
        for (p, out) in from.iter().zip(to) {
            *out = if p[..3].iter().all(|v| *v as i16 <= self.limit) { pack(self.table[p[0] as usize], self.table[p[1] as usize], self.table[p[2] as usize]) } else {
                let v = [0, 1, 2].map(|i| { let v = half(p[i]); if v.is_nan() { 0.0 } else { v.clamp(0.0, 65504.0) } });
                let max = self.white.max(v[0]).max(v[1]).max(v[2]);
                pack(encode(v[0] / max), encode(v[1] / max), encode(v[2] / max))
            };
        }
    }
}
fn pack(r: u8, g: u8, b: u8) -> u32 { 0xFF000000 | (r as u32) << 16 | (g as u32) << 8 | b as u32 }
fn encode(v: f32) -> u8 { if v.is_nan() { 0 } else { (255.0 * if v >= 1.0 { 1.0 } else if v <= 0.0031308 { 12.92 * v } else { 1.055 * v.powf(1.0 / 2.4) - 0.055 }).round() as u8 } }
fn half(h: u16) -> f32 {
    let (sign, e, m) = (if h >> 15 == 1 { -1.0 } else { 1.0 }, (h >> 10 & 31) as i32, (h & 1023) as f32);
    sign * match e { 0 => m * 2f32.powi(-24), 31 => if m == 0.0 { f32::INFINITY } else { f32::NAN }, _ => (1.0 + m / 1024.0) * 2f32.powi(e - 15) }
}
