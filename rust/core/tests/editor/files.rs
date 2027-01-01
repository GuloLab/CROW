//! Historique, sauvegarde automatique, images importées, pointeur.
use super::*;
use crow_core::{autosave::{AutoSave, DELAY}, editing::hit, geom::vec2, history::History, picture_import, project, recent::marker_of, render::flatten};
use std::{fs, path::Path, sync::Arc, time::{Duration, Instant}};

// ---- Historique
fn plus(d: &Document, x: f64) -> Document { let mut d = d.clone(); d.items.push(Arc::new(Annotation::arrow(pt(x, 0.0), pt(0.0, x), red()))); d }

#[test]
fn two_hundred_steps_back_and_forth() {
    let mut history = History::new(Arc::new(doc(100, 100, [])));
    let written = |h: &History| json::write(h.current()).unwrap(); // copie indépendante
    let mut states = vec![written(&history)];
    for i in 1..=200 { // ajouts, remplacements et suppressions mêlés
        let mut d = Document::clone(history.current());
        if i % 7 == 0 { d.items.remove(0); } else if i % 3 == 0 { d.items[0] = Arc::new(Annotation { style: Style::new(Color::BLUE, i as f64), ..Annotation::clone(&d.items[0]) }); } else { d = plus(&d, i as f64); }
        history.add(d);
        states.push(written(&history));
    }
    for state in states[..200].iter().rev() { history.undo(); assert_eq!(written(&history), *state); }
    assert!(!history.can_undo());
    history.undo(); // sans effet
    for state in &states[1..] { history.redo(); assert_eq!(written(&history), *state); }
    assert!(!history.can_redo());
    history.redo();
    assert_eq!(written(&history), states[200]);
}

#[test]
fn a_new_change_drops_what_was_undone() {
    let empty = Arc::new(doc(100, 100, []));
    let mut history = History::new(empty.clone());
    history.add(plus(&empty, 1.0));
    history.undo();
    history.add(Document::clone(&empty)); // rien n'a changé
    assert!(history.can_redo());
    history.add(plus(&empty, 2.0));
    assert!(!history.can_redo());
    history.undo();
    assert!(Arc::ptr_eq(history.current(), &empty));
    history.redo();
    let kept = history.current().clone();
    history.add(plus(&kept, 3.0));
    history.undo();
    history.clear();
    assert!(Arc::ptr_eq(history.current(), &kept) && !history.can_undo() && !history.can_redo());
}

// ---- Sauvegarde automatique
const W: i32 = 120;
const H: i32 = 80;
fn full() -> Document { doc(W, H, [note("mot de passe"), rect(8.0, 8.0, 50.0, 30.0)]) }
fn note(text: &str) -> Annotation { Annotation::text(pt(10.0, 10.0), text, "Segoe UI", 12.0, red()) }
fn cropped(width: i32) -> Arc<Document> { Arc::new(Document { crop: PixelRect::new(0, 0, width, 10), ..full() }) }
fn on_disk(path: &Path) -> Document { project::read(path).unwrap().document }
/// Attend le résultat de l'écriture en cours, sans avancer l'horloge du délai.
fn settle(save: &mut AutoSave, now: Instant, d: &Arc<Document>) -> Result<()> {
    for _ in 0..2000 { if let Some(done) = save.tick(now, || d.clone()) { return done; } std::thread::sleep(Duration::from_millis(5)); }
    panic!("écriture jamais finie");
}

#[test]
fn a_capture_is_saved_when_opened_then_soon_after_the_first_change() {
    let (folder, source, start) = (Folder::new(), noise(1, W, H), Instant::now());
    let path = folder.at("a.crow");
    let empty = Arc::new(doc(W, H, []));
    let mut save = AutoSave::new(path.clone(), empty.clone(), source.clone(), None);
    assert!(marker_of(&path).exists() && save.pending()); // présent au démarrage suivant : arrêt brutal
    settle(&mut save, start, &empty).unwrap();
    assert!(on_disk(&path).items.is_empty() && !save.pending());
    assert!(!{ save.changed(start, || empty.clone()); save.pending() }); // rien n'a changé

    let at = |ms: u64| start + Duration::from_millis(ms);
    for i in 1..20 { // modifications incessantes : le délai court depuis la première
        save.changed(at(i * 100), || cropped(i as i32));
        assert!(save.tick(at(i * 100), || cropped(i as i32)).is_none());
    }
    assert!(save.tick(at(99) + DELAY, || panic!("trop tôt")).is_none());
    assert!(save.tick(at(100) + DELAY, || cropped(21)).is_none());
    save.changed(at(150) + DELAY, || cropped(22)); // pendant l'écriture
    settle(&mut save, at(150) + DELAY, &cropped(22)).unwrap();
    assert!(on_disk(&path).crop.width == 21 && save.pending());

    save.save_now(Arc::new(full())).unwrap();
    assert!(!save.pending() && on_disk(&path).crop.width == W);
    save.release();
    assert_eq!(fs::read_dir(&folder.0).unwrap().count(), 1); // ni marqueur, ni reste
    assert_eq!(project::read(&path).unwrap().image, source);
}

/// Ailleurs que sous Windows, lire un fichier n'empêche pas de le remplacer.
#[cfg(windows)]
#[test]
fn a_file_held_by_another_program_keeps_its_content_until_it_is_free() {
    use std::os::windows::fs::OpenOptionsExt;
    let (folder, source, now) = (Folder::new(), noise(1, W, H), Instant::now());
    let path = folder.at("a.crow");
    let mut save = AutoSave::new(path.clone(), Arc::new(full()), source.clone(), None);
    save.save_now(Arc::new(full())).unwrap();
    let held = fs::OpenOptions::new().read(true).share_mode(1).open(&path).unwrap(); // lecture partagée seulement
    assert!(save.save_now(cropped(10)).is_err());
    assert!(save.replace(cropped(10), noise(2, W, H)).is_err());
    save.changed(now, || cropped(10));
    save.tick(now + DELAY, || cropped(10));
    assert!(settle(&mut save, now + DELAY, &cropped(10)).is_err() && save.pending()); // un nouvel essai suivra
    drop(held);
    assert_eq!(on_disk(&path).crop.width, W);
    assert!(save.tick(now + DELAY * 2, || cropped(10)).is_none());
    settle(&mut save, now + DELAY * 2, &cropped(10)).unwrap();
    let back = project::read(&path).unwrap();
    assert!(back.document.crop.width == 10 && back.image == source); // le remplacement manqué n'a rien changé
    save.release();
}

#[test]
fn a_purged_capture_keeps_nothing_of_the_old_one() {
    let (folder, source) = (Folder::new(), noise(1, W, H));
    let path = folder.at("a.crow");
    let mut save = AutoSave::new(path.clone(), Arc::new(full()), source.clone(), None);
    save.save_now(Arc::new(full())).unwrap();
    let old = on_disk(&path).source.sha256;
    let flat = flatten(&full(), &source);
    save.replace(Arc::new(doc(W, H, [])), flat.clone()).unwrap();
    let after = noise(2, W, H);
    assert_eq!(project::read(&path).unwrap().image, flat);
    save.replace(Arc::new(doc(W, H, [])), after.clone()).unwrap(); // document égal, image nouvelle : écrite quand même
    let back = project::read(&path).unwrap();
    assert!(back.image == after && back.document.items.is_empty() && back.document.source.sha256 != old);
    save.release();

    let png = export::png(&after); // rouvert : rien à écrire tant que rien ne change, et l'image garde son fichier
    let before = fs::metadata(&path).unwrap().modified().unwrap();
    let mut save = AutoSave::new(path.clone(), Arc::new(back.document.clone()), after, Some(png));
    assert!(!save.pending());
    save.save_now(Arc::new(back.document)).unwrap();
    assert_eq!(fs::metadata(&path).unwrap().modified().unwrap(), before);
    save.release();
    fs::remove_file(&path).unwrap(); // une fois fermé, rien ne le recrée
    assert_eq!(fs::read_dir(&folder.0).unwrap().count(), 0);
}

#[test]
fn text_being_typed_is_saved_too() {
    let mut s = session(Tool::Text, []);
    s.start_typing(Arc::new(note("")));
    assert_eq!(s.latest().items, s.document().items);
    s.set_text("en cours");
    assert!(text_of(&s.latest().items[0]) == "en cours" && s.document().items.is_empty());
    s.commit();
    assert!(Arc::ptr_eq(&s.latest(), s.document()));
    s.press(pt(300.0, 300.0), REACH, false); // un geste en cours portait sur l'ancienne image : abandonné
    s.move_to(pt(350.0, 350.0), false, &[]);
    s.restart(full(), noise(1, W, H));
    s.move_to(pt(10.0, 10.0), false, &[]);
    s.release();
    assert!(**s.document() == full_like(s.document()) && !s.can_undo() && !s.can_redo() && s.image().width() == W);
}
/// `full`, aux identifiants près.
fn full_like(d: &Document) -> Document { let mut f = full(); for (a, b) in f.items.iter_mut().zip(&d.items) { Arc::make_mut(a).id = b.id; } f }

// ---- Images et pointeur
#[test]
fn pictures_are_kept_apart_in_the_project_once_each() {
    let (folder, photo) = (Folder::new(), photo(40, 30));
    let (path, png) = (folder.at("a.crow"), export::png(&photo));
    let picture = Annotation { angle: 20.0, ..Annotation::picture(export::png(&noise(3, 20, 15)), pt(3.0, 4.0), pt(23.0, 19.0)) };
    let mut mirror = Annotation { id: Guid::new(), ..picture.clone() };
    if let Kind::Picture { mirrored, .. } = &mut mirror.kind { *mirrored = true; }
    let same = Annotation::picture(png.clone(), pt(0.0, 0.0), pt(10.0, 10.0)); // l'image d'origine, ajoutée à elle-même
    let d = doc(40, 30, [picture, mirror, same]).turned(false);
    project::write(&path, &d, &photo, &png).unwrap();
    let back = project::read(&path).unwrap();
    assert_eq!(flatten(&back.document, &back.image), flatten(&d, &photo));
    let zip = zip::ZipArchive::new(fs::File::open(&path).unwrap()).unwrap();
    assert_eq!(zip.file_names().filter(|n| n.as_ref().unwrap().starts_with("images/")).count(), 2); // celle d'origine et l'ajoutée
}

#[test]
fn imported_files_lose_everything_but_their_pixels() {
    // Exif d'un téléphone : nom de l'appareil (étiquette 271), image couchée (274, valeur 6).
    let (maker, jpeg) = (b"Appareil secret\0", export::jpeg(&photo(40, 30), 100));
    let exif = [b"Exif\0\0MM\0*", &[0, 0, 0, 8, 0, 2, 1, 15, 0, 2, 0, 0, 0, maker.len() as u8, 0, 0, 0, 38, 1, 18, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0][..], maker].concat();
    let file = [&jpeg[..2], &[0xFF, 0xE1, 0, exif.len() as u8 + 2], &exif, &jpeg[2..]].concat();
    let (folder, turned) = (Folder::new(), render::turned(&picture_import::read(&jpeg, 4096).unwrap(), 1, false));
    let path = folder.at("photo.JPG");
    fs::write(&path, &file).unwrap();
    assert!(picture_import::is_picture(&path) && !picture_import::is_picture(Path::new("a.txt")));
    let png = export::png(&picture_import::open(&path, picture_import::MAX_SIDE).unwrap());
    assert!(!png.windows(6).any(|w| w == b"secret"));
    assert_eq!(Bitmap::decode_png(&png, 4096, 1 << 24).unwrap().pixels(), turned.pixels());
    assert!(matches!(picture_import::read(&[1, 2, 3], 4096), Err(Fault::Damaged(_))));
    assert!(matches!(picture_import::open(&folder.at("absente.png"), 4096), Err(Fault::Io(_))));
    let wide = picture_import::read(&plain(0xFF12_3456, 5000, 10).to_png(), picture_import::MAX_SIDE).unwrap();
    assert_eq!((wide.width(), wide.height(), wide.pixel(2000, 4)), (4096, 8, 0xFF12_3456));
}

#[test]
fn a_clipboard_image_is_opaque_and_its_header_is_not_trusted() {
    // 2 × 2, de bas en haut ; `masks` suivent un en-tête de 40 octets, `colors` les indices d'une palette.
    let dib = |bits: u16, packing: u32, between: &[u8], rows: &[u8]| [&40u32.to_le_bytes()[..], &2i32.to_le_bytes(), &2i32.to_le_bytes(), &[1, 0], &bits.to_le_bytes(), &packing.to_le_bytes(), &[0; 20], between, rows].concat();
    let expected = vec![0xFF00_00FF, 0xFFFF_FFFF, 0xFFFF_0000, 0xFF00_FF00]; // bleu, blanc, puis rouge, vert
    let rows32 = [0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0]; // opacité à zéro
    let masks = [[0, 0, 255, 0], [0, 255, 0, 0], [255, 0, 0, 0]].concat();
    let palette = [[0, 0, 255, 0], [0, 255, 0, 0], [255, 0, 0, 0], [255, 255, 255, 0]].concat();
    let whole = [palette, vec![0; 252 * 4]].concat();
    for good in [dib(24, 0, &[], &[0, 0, 255, 0, 255, 0, 0, 0, 255, 0, 0, 255, 255, 255, 0, 0]), dib(32, 0, &[], &rows32), dib(32, 3, &masks, &rows32), dib(8, 0, &whole, &[0, 1, 0, 0, 2, 3, 0, 0])] {
        let image = picture_import::from_dib(&good).unwrap();
        assert_eq!((image.width(), image.pixels(), image.is_opaque()), (2, expected.clone(), true));
        for short in 0..40 { assert!(picture_import::from_dib(&good[..short]).is_none()); }
    }
    let mut wrong = dib(24, 0, &[], &[0; 16]);
    wrong[32..36].fill(0xFF); // une palette plus grande que tout
    assert!(picture_import::from_dib(&wrong).is_none());
    wrong[32..36].fill(0);
    wrong[4..12].fill(0x7F); // des côtés démesurés
    assert!(picture_import::from_dib(&wrong).is_none());
}

fn taken() -> Moment { Moment::new(2026, 12, 19, 1, 2, 3) }
fn pointer(x: f64, y: f64, width: i32, height: i32) -> Annotation {
    Annotation::new(Kind::Pointer { from: pt(x, y), to: pt(x + width as f64, y + height as f64), png: Png::new(plain(0xFFFF_0000, width, height).to_png()) }, Style::new(Color::default(), 0.0))
}

/// CAP-14 : le pointeur est un objet posé sur l'image, jamais fondu dedans.
#[test]
fn a_pointer_is_a_separate_object() {
    let image = plain(0xFFFF_FFFF, 10, 10);
    let d = Document::of(&image, taken(), Some(pointer(3.0, 4.0, 2, 2)));
    assert_eq!(flatten(&d, &image).pixel(3, 4), 0xFFFF_0000);
    assert_eq!(flatten(&Document { items: vec![], ..d.clone() }, &image), image);
    assert!(Arc::ptr_eq(hit(&d, pt(4.0, 5.0), 0.0).unwrap(), &d.items[0]));
    assert_eq!(d.items[0].moved(vec2(2.0, 1.0)).span(), Some((pt(5.0, 5.0), pt(7.0, 7.0))));
    assert_eq!((Document::of(&image, taken(), None).format_version(), d.format_version()), (1, 2)); // sans lui, lisible par la version précédente

    let tall = spanning(&pointer(10.0, 10.0, 1, 2), pt(10.0, 10.0), pt(20.0, 30.0));
    assert_eq!(tall.resized(0, pt(30.0, 50.0), false).span(), Some((pt(10.0, 10.0), pt(30.0, 50.0))));
    let size = to(&tall.grown(vec2(-1.0, 0.0))) - pt(10.0, 10.0); // au clavier
    assert!(size.x < 10.0 && (size.y / size.x - 2.0).abs() < 1e-9);
    assert!(to(&tall.resized(0, pt(0.0, 0.0), false)).x > 10.0); // jamais retourné ni réduit à rien
}
