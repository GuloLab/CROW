//! Images TIFF, que Skia ne sait pas lire : Windows les décode (WRT, images ajoutées).
use crow_core::{Bitmap, Fault, Result, document::MAX_PIXELS, log, picture_import};
use std::path::Path;
use windows::{Graphics::Imaging::{BitmapAlphaMode, BitmapDecoder, BitmapPixelFormat, BitmapTransform, ColorManagementMode, ExifOrientationMode}, Storage::Streams::{DataWriter, InMemoryRandomAccessStream}, core};

pub fn is(path: &Path) -> bool { path.extension().is_some_and(|e| e.eq_ignore_ascii_case("tif") || e.eq_ignore_ascii_case("tiff")) }

/// Bloque : à appeler hors du fil d'interface.
pub fn open(path: &Path, max_side: i32) -> Result<Bitmap> {
    let bytes = picture_import::bytes(path)?;
    match decode(&bytes) {
        Ok(Some(image)) => Ok(picture_import::fitted(&image, max_side)),
        Ok(None) => Err(Fault::Damaged("Image trop grande.")),
        Err(e) => { log::error("Image TIFF", &e); Err(Fault::Damaged("Image illisible.")) }
    }
}

/// `None` : trop grande, vu avant de la décoder.
fn decode(bytes: &[u8]) -> core::Result<Option<Bitmap>> {
    let stream = InMemoryRandomAccessStream::new()?;
    let writer = DataWriter::CreateDataWriter(&stream)?;
    writer.WriteBytes(bytes)?;
    writer.StoreAsync()?.join()?;
    let decoder = BitmapDecoder::CreateAsync(&stream)?.join()?;
    let (width, height) = (decoder.OrientedPixelWidth()?, decoder.OrientedPixelHeight()?);
    if width == 0 || height == 0 || width as i64 * height as i64 > MAX_PIXELS { return Ok(None); }
    let pixels = decoder.GetPixelDataTransformedAsync(BitmapPixelFormat::Bgra8, BitmapAlphaMode::Straight, &BitmapTransform::new()?, ExifOrientationMode::RespectExifOrientation, ColorManagementMode::DoNotColorManage)?.join()?.DetachPixelData()?;
    let opaque = pixels.as_chunks::<4>().0.iter().all(|p| p[3] == 255);
    Ok(Some(Bitmap::from_bytes(&pixels, width as i32, height as i32, opaque)))
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Deux pixels, rouge et bleu, sans compression.
    fn two() -> Vec<u8> {
        let mut out = b"II*\0\x08\0\0\0".to_vec();
        let entries: [(u16, u16, u32, u32); 10] = [(256, 3, 1, 2), (257, 3, 1, 1), (258, 3, 3, 134), (259, 3, 1, 1), (262, 3, 1, 2), (273, 4, 1, 140), (277, 3, 1, 3), (278, 3, 1, 1), (279, 4, 1, 6), (284, 3, 1, 1)];
        out.extend((entries.len() as u16).to_le_bytes());
        for (tag, kind, count, value) in entries { out.extend(tag.to_le_bytes()); out.extend(kind.to_le_bytes()); out.extend(count.to_le_bytes()); out.extend(value.to_le_bytes()); }
        out.extend([0; 4]);
        assert_eq!(out.len(), 134);
        out.extend([8, 0, 8, 0, 8, 0, 255, 0, 0, 0, 0, 255]);
        out
    }

    #[test]
    fn a_tiff_keeps_its_pixels_and_a_damaged_one_is_refused() {
        let image = decode(&two()).unwrap().unwrap();
        assert_eq!((image.width(), image.height(), image.is_opaque()), (2, 1, true));
        image.with_bytes(|b| assert_eq!(b, [0, 0, 255, 255, 255, 0, 0, 255]));
        assert!(decode(&two()[..100]).is_err());
    }
}
