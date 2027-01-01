//! Carte graphique, utilisable de plusieurs fils, et ce que Windows.Graphics.Capture en demande.
use windows::{
    Graphics::{Capture::*, DirectX::Direct3D11::IDirect3DDevice},
    Win32::{
        Foundation::*,
        Graphics::{Direct3D::D3D_DRIVER_TYPE_HARDWARE, Direct3D11::*, Dxgi::{*, Common::*}, Gdi::HMONITOR},
        System::WinRT::{Direct3D11::*, Graphics::Capture::IGraphicsCaptureItemInterop},
    },
    core::*,
};

/// Le même périphérique pour Direct3D et pour WGC.
#[derive(Clone)]
pub struct Device { pub d3d: ID3D11Device, pub context: ID3D11DeviceContext, pub winrt: IDirect3DDevice }
// Direct3D 11 accepte tous les fils une fois `SetMultithreadProtected` demandé, et les objets de Windows.Graphics.Capture sont « agiles » : Windows le garantit, la crate ne peut pas le savoir.
unsafe impl Send for Device {}
unsafe impl Sync for Device {}

impl Device {
    pub fn new(more: D3D11_CREATE_DEVICE_FLAG) -> Result<Device> {
        unsafe {
            let (mut device, mut context) = (None, None);
            D3D11CreateDevice(None, D3D_DRIVER_TYPE_HARDWARE, HMODULE::default(), D3D11_CREATE_DEVICE_BGRA_SUPPORT | more, None, D3D11_SDK_VERSION, Some(&mut device), None, Some(&mut context))?;
            let (Some(d3d), Some(context)) = (device, context) else { return Err(E_FAIL.into()) };
            let _ = d3d.cast::<ID3D11Multithread>()?.SetMultithreadProtected(true);
            let winrt = CreateDirect3D11DeviceFromDXGIDevice(&d3d.cast::<IDXGIDevice>()?)?.cast()?;
            Ok(Device { d3d, context, winrt })
        }
    }

    /// Sans cela, le pilote garde environ 80 Mo de tampons, même après l'abandon du périphérique (NFR-02).
    pub fn trim(&self) {
        unsafe {
            self.context.ClearState();
            self.context.Flush();
            if let Ok(d) = self.d3d.cast::<IDXGIDevice3>() { d.Trim(); }
        }
    }

    /// Une suite d'ordres que rien n'entrecoupe : l'encodeur se sert du même contexte, depuis un autre fil. Aucune image ne reste attachée.
    pub(crate) fn alone<T>(&self, draw: impl FnOnce(&ID3D11DeviceContext) -> T) -> T {
        unsafe {
            let threads = self.d3d.cast::<ID3D11Multithread>();
            if let Ok(t) = &threads { t.Enter(); }
            let done = draw(&self.context);
            self.context.ClearState();
            if let Ok(t) = &threads { t.Leave(); }
            done
        }
    }

    /// `pixels` : BGRA, pour une image qui ne changera pas.
    pub fn texture(&self, width: u32, height: u32, format: DXGI_FORMAT, pixels: Option<&[u32]>) -> Result<ID3D11Texture2D> {
        assert!(pixels.is_none_or(|p| p.len() == width as usize * height as usize));
        let about = D3D11_TEXTURE2D_DESC { Width: width, Height: height, MipLevels: 1, ArraySize: 1, Format: format, SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 }, BindFlags: (D3D11_BIND_RENDER_TARGET.0 | D3D11_BIND_SHADER_RESOURCE.0) as u32, ..Default::default() };
        let data = pixels.map(|p| D3D11_SUBRESOURCE_DATA { pSysMem: p.as_ptr().cast(), SysMemPitch: width * 4, SysMemSlicePitch: 0 });
        made(|t| unsafe { self.d3d.CreateTexture2D(&about, data.as_ref().map(|d| d as *const _), Some(t)) })
    }

    pub fn view(&self, texture: &ID3D11Texture2D) -> Result<ID3D11ShaderResourceView> { made(|v| unsafe { self.d3d.CreateShaderResourceView(texture, None, Some(v)) }) }

    /// `format` choisit le plan d'une texture NV12 : R8 pour la luminance, R8G8 pour la couleur.
    pub fn target(&self, texture: &ID3D11Texture2D, format: DXGI_FORMAT) -> Result<ID3D11RenderTargetView> {
        let about = D3D11_RENDER_TARGET_VIEW_DESC { Format: format, ViewDimension: D3D11_RTV_DIMENSION_TEXTURE2D, Anonymous: D3D11_RENDER_TARGET_VIEW_DESC_0 { Texture2D: D3D11_TEX2D_RTV { MipSlice: 0 } } };
        made(|v| unsafe { self.d3d.CreateRenderTargetView(texture, Some(&about), Some(v)) })
    }
}

/// Ce que rend une création de Direct3D, sans jamais supposer qu'elle a réussi.
pub(crate) fn made<T>(make: impl FnOnce(&mut Option<T>) -> Result<()>) -> Result<T> {
    let mut all = None;
    make(&mut all)?;
    all.ok_or_else(|| E_FAIL.into())
}

/// La poignée est celle d'un écran, ou celle d'une fenêtre.
pub fn item(handle: isize, window: bool) -> Result<GraphicsCaptureItem> {
    let interop = factory::<GraphicsCaptureItem, IGraphicsCaptureItemInterop>()?;
    unsafe { if window { interop.CreateForWindow(HWND(handle as _)) } else { interop.CreateForMonitor(HMONITOR(handle as _)) } }
}

pub fn texture(frame: &Direct3D11CaptureFrame) -> Result<ID3D11Texture2D> { unsafe { frame.Surface()?.cast::<IDirect3DDxgiInterfaceAccess>()?.GetInterface() } }
