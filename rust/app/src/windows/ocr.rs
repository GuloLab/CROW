//! Texte d'une image, lu sur ce poste par Windows : rien n'est envoyé (CAP-19). Ces fonctions bloquent.
use crow_core::{Bitmap, Rect, log, screen_text::{self, Lines}, shots::TextWord};
use windows::{Graphics::Imaging::{BitmapAlphaMode, BitmapPixelFormat, SoftwareBitmap}, Media::Ocr::OcrEngine, Storage::Streams::DataWriter, core::Result};

/// À dire quand rien ne peut lire.
pub const MISSING: &str = crow_core::strings::TEXT_FAILED_TEXT;

/// Propre à Linux, où la lecture s'installe à part.
pub fn is_there() -> bool { true }

/// Mots, ligne par ligne, de haut en bas ; `None` si Windows n'a aucune langue pour lire.
pub fn lines(image: &Bitmap) -> Option<Lines> {
    let engine = OcrEngine::TryCreateFromUserProfileLanguages().ok()?;
    let largest = OcrEngine::MaxImageDimension().unwrap_or(2600) as f64;
    screen_text::lines(image, largest, |large| read(&engine, large)).inspect_err(|e| log::error("Lecture du texte", e)).ok()
}
pub fn text(image: &Bitmap) -> Option<String> { lines(image).map(|l| screen_text::text(&l)) }

fn read(engine: &OcrEngine, image: &Bitmap) -> Result<Lines> {
    let writer = DataWriter::new()?;
    image.with_bytes(|b| writer.WriteBytes(b))?;
    let bitmap = SoftwareBitmap::CreateCopyWithAlphaFromBuffer(&writer.DetachBuffer()?, BitmapPixelFormat::Bgra8, image.width(), image.height(), BitmapAlphaMode::Ignore)?;
    let mut all = vec![];
    for line in engine.RecognizeAsync(&bitmap)?.join()?.Lines()? {
        let mut words = vec![];
        for w in line.Words()? { let r = w.BoundingRect()?; words.push(TextWord { text: w.Text()?.to_string_lossy(), place: Rect::new(r.X as f64, r.Y as f64, r.Width as f64, r.Height as f64) }); }
        all.push(words);
    }
    Ok(all)
}
