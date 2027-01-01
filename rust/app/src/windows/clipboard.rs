//! Copie d'une image aplatie, d'un fichier ou d'un texte, pour toute application.
use super::wide;
use crow_core::{Bitmap, export, log};
use std::{path::Path, time::Duration};
use windows::{Win32::{Foundation::*, System::{DataExchange::*, Memory::*, Ole::*}, UI::Shell::DROPFILES}, core::Result};

/// Un fichier BMP sans ses 14 premiers octets, sur fond blanc.
pub fn dib(image: &Bitmap) -> Vec<u8> {
    let (w, h) = (image.width() as usize, image.height() as usize);
    let row = (w * 3).next_multiple_of(4);
    let mut out = Vec::with_capacity(40 + row * h);
    for v in [40, w as u32, h as u32, 1 | 24 << 16, 0, (row * h) as u32, 3780, 3780, 0, 0] { out.extend(v.to_le_bytes()); }
    export::on_white(image).with_bytes(|b| for y in (0..h).rev() {
        for p in b[y * w * 4..][..w * 4].as_chunks::<4>().0 { out.extend(&p[..3]); }
        out.resize(out.len().next_multiple_of(4), 0);
    });
    out
}

/// PNG exact pour les navigateurs et Office, image standard pour le reste ; Windows en tire les autres formats. Faux si une autre application occupe le presse-papiers.
pub fn image(png: &[u8], dib: &[u8]) -> bool { put(&[(named("PNG"), png), (CF_DIB.0 as u32, dib), private()]) }

/// Texte lu dans une image.
pub fn words(text: &str) -> bool {
    let bytes: Vec<u8> = wide(text).iter().flat_map(|u| u.to_le_bytes()).collect();
    put(&[(CF_UNICODETEXT.0 as u32, &bytes), private()])
}

/// Le fichier lui-même, à coller dans un dossier, un message ou une conversation.
pub fn file(path: &Path) -> bool { put(&[(CF_HDROP.0 as u32, &dropped(&[path]))]) }

/// Liste de fichiers, telle que l'Explorateur la donne.
pub fn dropped(paths: &[&Path]) -> Vec<u8> {
    let head = DROPFILES { pFiles: size_of::<DROPFILES>() as u32, fWide: true.into(), ..Default::default() };
    let mut out = unsafe { std::slice::from_raw_parts(&raw const head as *const u8, size_of::<DROPFILES>()) }.to_vec();
    for p in paths { out.extend(wide(&p.to_string_lossy()).iter().flat_map(|u| u.to_le_bytes())); }
    out.extend([0, 0]);
    out
}

fn named(name: &str) -> u32 { unsafe { RegisterClipboardFormatW(windows::core::PCWSTR(wide(name).as_ptr())) } }
/// 0 : reste sur ce PC, même si Windows synchronise le presse-papiers.
fn private() -> (u32, &'static [u8]) { (named("CanUploadToCloudClipboard"), &[0; 4]) }

/// Ce qu'un essai automatique copie va dans un fichier : le presse-papiers est celui de l'utilisateur, même sur un bureau invisible.
fn kept(format: u32) -> Option<std::path::PathBuf> { crate::names::TEST.as_ref().map(|t| t.join(format!("presse-papiers.{}", if format == CF_UNICODETEXT.0 as u32 { "txt" } else if format == CF_DIB.0 as u32 { "dib" } else if format == CF_HDROP.0 as u32 { "drop" } else if format == named("PNG") { "png" } else { "autre" }))) }

fn put(all: &[(u32, &[u8])]) -> bool {
    if crate::names::TEST.is_some() { return all.iter().all(|(f, bytes)| kept(*f).is_some_and(|p| std::fs::write(p, bytes).is_ok())); }
    unsafe {
        let done = open().and_then(|()| {
            let done = EmptyClipboard().and_then(|()| all.iter().try_for_each(|(format, bytes)| give(*format, bytes)));
            let _ = CloseClipboard();
            done
        });
        if let Err(e) = &done { log::error("Presse-papiers", e); }
        done.is_ok()
    }
}

/// Une autre application l'occupe souvent un instant.
fn open() -> Result<()> {
    let mut opened = Ok(());
    for n in 0..11 {
        if n > 0 { std::thread::sleep(Duration::from_millis(100)); }
        opened = unsafe { OpenClipboard(Some(super::hotkeys::ears())) };
        if opened.is_ok() { break; }
    }
    opened
}

/// Le presse-papiers devient propriétaire de cette mémoire.
fn give(format: u32, bytes: &[u8]) -> Result<()> {
    unsafe {
        let memory = GlobalAlloc(GMEM_MOVEABLE, bytes.len())?;
        let to = GlobalLock(memory);
        if to.is_null() { let _ = GlobalFree(Some(memory)); return Err(E_OUTOFMEMORY.into()); }
        std::ptr::copy_nonoverlapping(bytes.as_ptr(), to as *mut u8, bytes.len());
        let _ = GlobalUnlock(memory);
        SetClipboardData(format, Some(HANDLE(memory.0))).map(|_| ()).inspect_err(|_| { let _ = GlobalFree(Some(memory)); })
    }
}

/// Image du presse-papiers : PNG s'il y en a un, sinon l'image standard. `Err` : une autre application l'occupe.
pub fn read_image() -> std::io::Result<Option<Bitmap>> {
    let decode = |png: &[u8]| Bitmap::decode_png(png, crow_core::document::MAX_SIDE as u32, crow_core::document::MAX_PIXELS as u64).ok();
    if let Some(p) = kept(named("PNG")) { return Ok(std::fs::read(p).ok().and_then(|png| decode(&png))); }
    unsafe {
        open()?;
        let png = read(named("PNG"));
        let dib = if png.is_none() { read(CF_DIB.0 as u32) } else { None };
        let _ = CloseClipboard();
        Ok(match png { Some(png) => decode(&png), None => dib.and_then(|d| crow_core::picture_import::from_dib(&d)) })
    }
}

unsafe fn read(format: u32) -> Option<Vec<u8>> {
    unsafe {
        let memory = HGLOBAL(GetClipboardData(format).ok()?.0);
        let from = GlobalLock(memory);
        if from.is_null() { return None; }
        let bytes = std::slice::from_raw_parts(from as *const u8, GlobalSize(memory)).to_vec();
        let _ = GlobalUnlock(memory);
        Some(bytes)
    }
}

/// Fichiers copiés dans l'Explorateur.
pub fn read_files() -> std::io::Result<Vec<std::path::PathBuf>> {
    use windows::Win32::UI::Shell::{DragQueryFileW, HDROP};
    let mut found = vec![];
    if crate::names::TEST.is_some() { return Ok(found); }
    unsafe {
        open()?;
        if let Ok(h) = GetClipboardData(CF_HDROP.0 as u32) {
            let drop = HDROP(h.0);
            for i in 0..DragQueryFileW(drop, u32::MAX, None) {
                let mut name = vec![0u16; DragQueryFileW(drop, i, None) as usize + 1];
                DragQueryFileW(drop, i, Some(&mut name));
                found.push(super::text(&name).into());
            }
        }
        let _ = CloseClipboard();
    }
    Ok(found)
}
