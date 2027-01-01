//! Projet .crow (ARCH § 9.1). Il peut venir d'ailleurs : seules les entrées attendues sont lues, en mémoire et avec des limites.
use crate::{Bitmap, Document, Fault, Kind, Png, Result, bitmap::sha256, document::{ImageRef, MAX_PIXELS, MAX_SIDE}, export, json, render};
use skia_safe::{Rect, surfaces};
use std::{collections::HashMap, fs::File, io::{Cursor, Read, Write}, path::Path, sync::Arc};
use zip::{CompressionMethod, ZipArchive, ZipWriter, write::SimpleFileOptions};

const MAX_DOCUMENT: u64 = 50 << 20;
const MAX_IMAGE: u64 = 1 << 30;
const MAX_PREVIEW: u64 = 4 << 20;
const PREVIEW_SIDE: i32 = 320;

pub struct Project {
    pub document: Document,
    pub image: Bitmap,
    /// Fichier de l'image d'origine.
    pub png: Vec<u8>,
}

/// `png` : image d'origine, qui contient ce que les masques cachent.
pub fn write(path: &Path, document: &Document, image: &Bitmap, png: &[u8]) -> Result<()> { export::write(path, &bytes(document, image, png)?) }

pub fn bytes(document: &Document, image: &Bitmap, png: &[u8]) -> Result<Vec<u8>> {
    let hash = sha256(png);
    let json = json::write(&Document { source: ImageRef { sha256: hash.clone(), ..document.source.clone() }, ..document.clone() })?;
    // Aplatie en taille réelle avant d'être réduite : rien ne filtre au bord d'un masque.
    let preview = export::png(&reduced(&render::finished(document, image)));
    let mut zip = ZipWriter::new(Cursor::new(vec![]));
    let mut add = |name: &str, content: &[u8], method| -> zip::result::ZipResult<()> {
        zip.start_file(name, SimpleFileOptions::default().compression_method(method).compression_level((method == CompressionMethod::Deflated).then_some(1)))?;
        Ok(zip.write_all(content)?)
    };
    let done = (|| {
        add("document.json", &json, CompressionMethod::Deflated)?;
        add(&format!("images/{hash}.png"), png, CompressionMethod::Stored)?;
        for (name, picture) in document.pictures() { if name != hash { add(&format!("images/{name}.png"), picture.bytes(), CompressionMethod::Stored)?; } }
        add("preview.png", &preview, CompressionMethod::Stored)
    })();
    done.map_err(|_| Fault::Damaged("Projet impossible à écrire."))?;
    Ok(zip.finish().map_err(|_| Fault::Damaged("Projet impossible à écrire."))?.into_inner())
}

fn reduced(image: &Bitmap) -> Bitmap {
    let scale = (PREVIEW_SIDE as f64 / image.width().max(image.height()) as f64).min(1.0);
    if scale == 1.0 { return image.clone(); }
    let side = |v: i32| ((v as f64 * scale).round() as i32).max(1);
    let (w, h) = (side(image.width()), side(image.height()));
    let mut surface = surfaces::raster_n32_premul((w, h)).expect("surface");
    surface.canvas().draw_image_rect_with_sampling_options(image.skia(), None, Rect::from_wh(w as f32, h as f32), render::smooth(), &Default::default());
    Bitmap::from_skia(&surface.image_snapshot()).expect("image")
}

pub fn read(path: &Path) -> Result<Project> { read_limited(path, MAX_IMAGE) }

/// `max_added` : octets de toutes les images ajoutées réunies : un pixel peut en cacher un milliard.
pub fn read_limited(path: &Path, mut max_added: u64) -> Result<Project> {
    let mut zip = open(path)?;
    let mut document = json::read(&entry(&mut zip, "document.json", MAX_DOCUMENT)?)?;
    let png = image_entry(&mut zip, &document.source.sha256, MAX_IMAGE)?;
    let image = Bitmap::decode_png(&png, MAX_SIDE as u32, MAX_PIXELS as u64)?;
    let (width, height) = document.source.uncut();
    if (image.width(), image.height()) != if document.source.turns % 2 == 1 { (height, width) } else { (width, height) } { return Err(Fault::Damaged("Dimensions incohérentes.")); }

    let mut known = HashMap::from([(document.source.sha256.clone(), Png::new(png.clone()))]); // une même image ajoutée dix fois n'est lue qu'une
    let mut pixels = 0;
    for a in &mut document.items {
        let Kind::Picture { sha256, png, .. } = &mut Arc::make_mut(a).kind else { continue };
        if let Some(found) = known.get(sha256.as_str()) { render::check_picture(found)?; *png = found.clone(); continue; }
        *png = Png::new(image_entry(&mut zip, sha256, max_added)?);
        max_added -= png.bytes().len() as u64;
        let (w, h) = render::check_picture(png)?;
        pixels += w as i64 * h as i64;
        if pixels > MAX_PIXELS { return Err(Fault::Damaged("Trop d'images.")); }
        known.insert(sha256.clone(), png.clone());
    }
    Ok(Project { document, image, png })
}

/// Document seul, sans ses images.
pub fn document(path: &Path) -> Result<Document> { json::read(&entry(&mut open(path)?, "document.json", MAX_DOCUMENT)?) }

/// Vignette et taille de l'image finale, vide si le document est illisible. Aucune si la vignette l'est aussi.
pub fn preview(path: &Path) -> Option<(Bitmap, (i32, i32))> {
    let (preview, document) = {
        let mut zip = open(path).ok()?; // refermé avant de décoder : l'éditeur ne peut pas enregistrer entre-temps
        (entry(&mut zip, "preview.png", MAX_PREVIEW).ok()?, entry(&mut zip, "document.json", MAX_DOCUMENT).ok()?)
    };
    let image = Bitmap::decode_png(&preview, PREVIEW_SIDE as u32, (PREVIEW_SIDE * PREVIEW_SIDE) as u64).ok()?;
    Some((image, json::read(&document).map_or((0, 0), |d| d.size()))) // la vignette, elle, est bonne
}

fn open(path: &Path) -> Result<ZipArchive<File>> {
    ZipArchive::new(File::open(path)?).map_err(|e| match e { zip::result::ZipError::Io(e) if e.kind() != std::io::ErrorKind::UnexpectedEof => Fault::Io(e), _ => Fault::Damaged("Projet illisible.") })
}

fn image_entry(zip: &mut ZipArchive<File>, hash: &str, max: u64) -> Result<Vec<u8>> {
    if hash.len() != 64 || !hash.bytes().all(|b| matches!(b, b'0'..=b'9' | b'a'..=b'f')) { return Err(Fault::Damaged("Empreinte invalide.")); }
    let png = entry(zip, &format!("images/{hash}.png"), max)?;
    if sha256(&png) == hash { Ok(png) } else { Err(Fault::Damaged("Image modifiée.")) }
}

fn entry(zip: &mut ZipArchive<File>, name: &str, max: u64) -> Result<Vec<u8>> {
    let from = zip.by_name(name).map_err(|_| Fault::Damaged("Projet incomplet."))?;
    let mut out = vec![];
    from.take(max + 1).read_to_end(&mut out).map_err(|_| Fault::Damaged("Projet abîmé."))?; // la taille annoncée peut mentir
    if out.len() as u64 > max { Err(Fault::Damaged("Projet trop gros.")) } else { Ok(out) }
}
