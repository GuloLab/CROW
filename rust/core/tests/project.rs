mod common;
use common::*;
use crow_core::{document::{Finish, ImageRef}, geom::pt, project::{self, preview, read, read_limited}, render::{finished, flatten}, *};
use std::{fs, io::{Cursor, Read, Write}, path::PathBuf};
use zip::{ZipArchive, ZipWriter, write::SimpleFileOptions};

const W: i32 = 120;
const H: i32 = 80;
fn full() -> Document {
    Document { crop: PixelRect::new(5, 5, 100, 60), captured: Moment::new(2026, 12, 19, 1, 2, 3), ..doc(W, H, [Annotation::text(pt(10.0, 10.0), "mot de passe", "Segoe UI", 12.0, red()), Annotation::redaction(pt(8.0, 8.0), pt(90.0, 30.0), red()), Annotation::arrow(pt(20.0, 40.0), pt(60.0, 60.0), red())]) }
}
fn saved(f: &Folder, name: &str) -> PathBuf { let p = f.at(name); project::write(&p, &full(), &noise(1, W, H), &export::png(&noise(1, W, H))).unwrap(); p }
fn damaged<T>(r: Result<T>) -> bool { matches!(r, Err(Fault::Damaged(_))) }

#[test]
fn project_comes_back_identical() {
    let f = Folder::new();
    let back = read(&saved(&f, "a.crow")).unwrap();
    assert_eq!(Document { source: full().source, ..back.document.clone() }, Document { items: back.document.items.clone(), ..full() });
    for (a, b) in full().items.iter().zip(&back.document.items) { assert_eq!((&a.kind, &a.style), (&b.kind, &b.style)); }
    assert_eq!(back.image, noise(1, W, H));
    assert_eq!(flatten(&full(), &noise(1, W, H)), flatten(&back.document, &back.image));
    let names: Vec<String> = ZipArchive::new(fs::File::open(f.at("a.crow")).unwrap()).unwrap().file_names().map(|n| n.unwrap().into_owned()).collect();
    assert_eq!(names, ["document.json".into(), format!("images/{}.png", back.document.source.sha256), "preview.png".into()]);
}

#[test]
fn preview_is_flat_and_small() {
    let f = Folder::new();
    let (one, size) = preview(&saved(&f, "a.crow")).unwrap();
    assert_eq!((size, one.width(), one.height()), ((100, 60), 100, 60)); // le cadre, pas l'image entière
    assert_eq!(one.pixel(20, 10), 0xFFFF_0000); // sous le masque
    let wide = plain(0xFF00_0000, 4000, 3);
    project::write(&f.at("b.crow"), &doc(4000, 3, []), &wide, &export::png(&wide)).unwrap();
    let (small, _) = preview(&f.at("b.crow")).unwrap();
    assert_eq!((small.width(), small.height()), (320, 1));
}

/// Réécrit une entrée du projet, sans rien changer d'autre.
fn altered(f: &Folder, start: &str, change: impl Fn(Vec<u8>) -> Vec<u8>) -> PathBuf {
    let mut old = ZipArchive::new(fs::File::open(saved(f, "a.crow")).unwrap()).unwrap();
    let mut new = ZipWriter::new(Cursor::new(vec![]));
    for i in 0..old.len() {
        let mut e = old.by_index(i).unwrap();
        let (name, mut content) = (e.name().unwrap().into_owned(), vec![]);
        e.read_to_end(&mut content).unwrap();
        new.start_file(&name, SimpleFileOptions::default()).unwrap();
        new.write_all(&if name.starts_with(start) { change(content) } else { content }).unwrap();
    }
    fs::write(f.at("altered.crow"), new.finish().unwrap().into_inner()).unwrap();
    f.at("altered.crow")
}
fn replaced(json: Vec<u8>, from: &str, to: &str) -> Vec<u8> { let t = String::from_utf8(json).unwrap(); assert!(t.contains(from)); t.replace(from, to).into_bytes() }

#[test]
fn damaged_files_are_refused() {
    let f = Folder::new();
    let whole = fs::read(saved(&f, "a.crow")).unwrap();
    for length in (0..whole.len()).step_by(997) { // tronqué n'importe où
        fs::write(f.at("t.crow"), &whole[..length]).unwrap();
        assert!(damaged(read(&f.at("t.crow"))) && preview(&f.at("t.crow")).is_none(), "{length}");
    }
    let hash = read(&f.at("a.crow")).unwrap().document.source.sha256;
    assert!(damaged(read(&altered(&f, "images/", |mut p| { let i = p.len() - 20; p[i] ^= 1; p })))); // un bit changé
    assert!(damaged(read(&altered(&f, "document.json", |j| replaced(j, &hash, "../../secret")))));
    assert!(damaged(read(&altered(&f, "document.json", |j| replaced(j, "\"width\":120", "\"width\":121")))));
    assert!(damaged(read(&altered(&f, "document.json", |_| vec![0; (50 << 20) + 1])))); // quelques kilo-octets une fois compressé
    assert!(matches!(read(&f.at("absent.crow")), Err(Fault::Io(_))));
    assert!(matches!(read(&altered(&f, "document.json", |j| replaced(j, "\"formatVersion\":1", "\"formatVersion\":99"))), Err(Fault::Newer)));
}

#[test]
fn added_images_share_one_limit_in_bytes() {
    let (f, a, b) = (Folder::new(), export::png(&noise(3, W, H)), export::png(&noise(4, W, H)));
    let d = doc(W, H, [Annotation::picture(a.clone(), pt(0.0, 0.0), pt(9.0, 9.0)), Annotation::picture(b.clone(), pt(0.0, 0.0), pt(9.0, 9.0)), Annotation::picture(a.clone(), pt(5.0, 5.0), pt(9.0, 9.0))]);
    project::write(&f.at("i.crow"), &d, &noise(1, W, H), &export::png(&noise(1, W, H))).unwrap();
    let both = (a.len() + b.len()) as u64;
    assert_eq!(read_limited(&f.at("i.crow"), both).unwrap().document.items.len(), 3); // la même deux fois ne compte qu'une
    assert!(damaged(read_limited(&f.at("i.crow"), both - 1)));
}

#[test]
fn giant_image_is_refused_before_decoding() {
    let (f, mut png) = (Folder::new(), export::png(&noise(1, W, H)));
    png[16..20].copy_from_slice(&30_000u32.to_be_bytes());
    png[20..24].copy_from_slice(&30_000u32.to_be_bytes());
    project::write(&f.at("g.crow"), &full(), &noise(1, W, H), &png).unwrap(); // 900 mégapixels annoncés
    assert!(matches!(read(&f.at("g.crow")), Err(Fault::Damaged("Image trop grande."))));
}

#[test]
fn a_project_keeps_all_of_it() {
    let (f, photo) = (Folder::new(), photo(50, 40));
    let lens = Annotation { locked: true, ..Annotation::new(Kind::Lens { from: pt(5.0, 5.0), to: pt(25.0, 25.0), focus: pt(30.0, 10.0), zoom: 2.0 }, red()) };
    let d = Document { finish: Some(Finish { border: 4, color: Color::WHITE, shadow: true, scale: 2.0 }), ..doc(50, 40, [lens]).without(true, 5, 10).turned(false) }.tagged(["facture", " 2026 ", "Facture"]);
    project::write(&f.at("p.crow"), &d, &photo, &export::png(&photo)).unwrap();
    let back = read(&f.at("p.crow")).unwrap();
    assert_eq!(finished(&d, &photo), finished(&back.document, &back.image));
    assert_eq!((back.document.format_version(), back.document.finish, back.document.tags), (7, d.finish, Some(vec!["facture".into(), "2026".into()])));
    assert_eq!(preview(&f.at("p.crow")).unwrap().1, d.size());
    let _ = ImageRef::default();
}

#[test]
fn every_format_keeps_the_image_and_nothing_else() {
    let image = finished(&Document { finish: Some(Finish { border: 2, color: Color::LIME, shadow: true, scale: 1.0 }), ..doc(50, 40, [rect(5.0, 5.0, 40.0, 30.0)]) }, &photo(50, 40));
    let decoded = |bytes: &[u8]| Bitmap::from_skia(&skia_safe::Image::from_encoded(skia_safe::Data::new_copy(bytes)).unwrap()).unwrap();
    assert_eq!(Bitmap::decode_png(&export::png(&image), 500, 250_000).unwrap(), image);
    assert!(image.to_png() == export::png(&image)); // un seul réglage : copier serait sinon jusqu'à quatre fois plus lent qu'enregistrer
    let webp = decoded(&export::webp(&image).unwrap());
    for (a, b) in image.pixels().iter().zip(webp.pixels()) { if a >> 24 == 255 { assert_eq!(*a, b); } else { assert_eq!(a >> 24, b >> 24); } }
    assert!(damaged(export::webp(&plain(0xFF00_0000, 17_000, 1))));
    let jpeg = decoded(&export::jpeg(&image, 95));
    assert!(jpeg.is_opaque() && (jpeg.pixel(0, 0) & 255) > 230); // blanc là où l'image est vide
    let pdf = export::pdf([&image, &image]);
    let text = String::from_utf8_lossy(&pdf);
    assert!(pdf.starts_with(b"%PDF") && !text.contains("CreationDate") && text.contains("/Count 2"));
    assert_eq!(export::file_name(Moment::new(2026, 1, 2, 3, 4, 5)), "CROW_2026-01-02_030405");
}
