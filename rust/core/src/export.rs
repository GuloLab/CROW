//! Image → fichier, pixels seuls : ni vignette, ni texte, ni date. Pour sortir de CROW, l'image est toujours aplatie (WRT-06) ; l'original ne va que dans le projet.
use crate::{Bitmap, Fault, Guid, Moment, Result};
use skia_safe::{SamplingOptions, jpeg_encoder, pdf, png_encoder, webp_encoder};
use std::{fs::{self, File}, io::Write, path::{Path, PathBuf}, thread, time::Duration};

/// Ordre du filtre de « Enregistrer ».
pub const FORMATS: [&str; 4] = ["png", "jpg", "webp", "pdf"];

pub fn file_name(captured: Moment) -> String {
    let ((y, m, d), (h, n, s)) = (captured.date(), captured.time());
    format!("CROW_{y:04}-{m:02}-{d:02}_{h:02}{n:02}{s:02}")
}
fn extension(path: &Path) -> String { path.extension().map(|e| e.to_string_lossy().to_lowercase()).unwrap_or_default() }
pub fn is_jpeg(path: &Path) -> bool { matches!(extension(path).as_str(), "jpg" | "jpeg") }
pub fn is_supported(path: &Path) -> bool { is_jpeg(path) || FORMATS.contains(&extension(path).as_str()) }

/// Au format que demande l'extension. `quality` : pour un JPG, de 1 à 100.
pub fn encode(path: &Path, image: &Bitmap, quality: u32) -> Result<Vec<u8>> {
    match extension(path).as_str() { "jpg" | "jpeg" => Ok(jpeg(image, quality)), "webp" => webp(image), "pdf" => Ok(pdf(std::iter::once(image))), _ => Ok(png(image)) }
}

pub fn png(image: &Bitmap) -> Vec<u8> {
    let (mut out, mut options) = (vec![], png_encoder::Options::default());
    options.z_lib_level = 4; // deux fois plus rapide que 6, pour quelques pour cent de plus
    options.filter_flags = png_encoder::FilterFlag::UP; // les essayer tous à chaque ligne prend jusqu'à deux fois plus de temps, pour 2 % de moins au mieux
    assert!(png_encoder::encode(&image.skia().peek_pixels().expect("pixels"), &mut out, &options));
    out
}

pub fn jpeg(image: &Bitmap, quality: u32) -> Vec<u8> {
    let (image, mut out) = (on_white(image), vec![]);
    assert!(jpeg_encoder::encode(&image.skia().peek_pixels().expect("pixels"), &mut out, &jpeg_encoder::Options { quality: quality.clamp(1, 100), ..Default::default() }));
    out
}

/// Sans perte : les images qui en admettent ont le JPG. Refusé au-delà de 16 383 pixels de côté, limite du format.
pub fn webp(image: &Bitmap) -> Result<Vec<u8>> {
    let mut out = vec![];
    let options = webp_encoder::Options { compression: webp_encoder::Compression::Lossless, quality: 60.0, method: None };
    if webp_encoder::encode(&image.skia().peek_pixels().expect("pixels"), &mut out, &options) { Ok(out) } else { Err(Fault::Damaged("Image trop grande pour le WebP.")) }
}

/// Une page par image, à sa taille, sans perte.
pub fn pdf<'a>(images: impl IntoIterator<Item = &'a Bitmap>) -> Vec<u8> {
    let mut out = vec![];
    let mut document = pdf::new_document(&mut out, None);
    for image in images {
        let scale = (14400.0 / image.width().max(image.height()) as f32).min(0.75); // 96 pixels par pouce ; une page ne dépasse pas 200 pouces
        let mut page = document.begin_page((image.width() as f32 * scale, image.height() as f32 * scale), None);
        page.canvas().scale((scale, scale));
        page.canvas().draw_image_with_sampling_options(on_white(image).skia(), (0, 0), SamplingOptions::default(), None);
        document = page.end_page();
    }
    document.close();
    out
}

/// Les vides entre deux écrans sont transparents ; là où la transparence n'existe pas, ils seraient noirs.
pub fn on_white(image: &Bitmap) -> Bitmap {
    if image.is_opaque() { return image.clone(); }
    let bytes = image.with_bytes(|b| b.as_chunks::<4>().0.iter().flat_map(|p| {
        let a = p[3] as u32;
        let mix = |v: u8| ((v as u32 * a + 255 * (255 - a) + 127) / 255) as u8;
        [mix(p[0]), mix(p[1]), mix(p[2]), 255]
    }).collect::<Vec<u8>>());
    Bitmap::from_bytes(&bytes, image.width(), image.height(), true)
}

/// Écrit à côté puis remplace : une coupure laisse l'ancien fichier ou le nouveau, jamais un fichier tronqué.
pub fn write(path: &Path, content: &[u8]) -> Result<()> {
    let mut name = path.as_os_str().to_owned();
    name.push(format!(".{}.tmp", Guid::new().to_string().replace('-', "")));
    let temp = PathBuf::from(name);
    let done = (|| {
        let mut file = File::create_new(&temp)?;
        file.write_all(content)?;
        file.sync_all()?;
        drop(file);
        for tries in 0.. { // lu un instant par l'historique ou un antivirus
            match fs::rename(&temp, path) { Err(_) if tries < 10 => thread::sleep(Duration::from_millis(20)), done => return done }
        }
        unreachable!()
    })();
    if done.is_err() { let _ = fs::remove_file(&temp); }
    Ok(done?)
}
