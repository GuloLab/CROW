//! Index, guides et captures récentes (CaptureIndexTests, LibraryTests et AutomationTests : ce qui les concerne).
mod common;
use common::{Folder, plain};
use crow_core::{geom::pt, guides, index::{CaptureIndex, fold}, project, recent::{self, SavedCapture}, shots::StepShot, *};
use std::{cell::Cell, fs, path::{Path, PathBuf}, time::{Duration, Instant, SystemTime, UNIX_EPOCH}};

fn white() -> Bitmap { plain(0xFFFF_FFFF, 60, 30) }

fn write(folder: &Folder, name: &str, change: impl FnOnce(Document) -> Document) -> PathBuf {
    let image = white();
    let path = folder.at(&format!("{name}.crow"));
    project::write(&path, &change(Document::of(&image, Moment::now(), None)), &image, &image.to_png()).unwrap();
    path
}
fn capture(folder: &Folder, name: &str, tags: &[&str]) -> PathBuf { write(folder, name, |d| d.tagged(tags)) }

fn index(folder: &Folder) -> CaptureIndex { CaptureIndex::new(&folder.0, folder.at("index.json")) }

fn refresh(index: &CaptureIndex, with_text: bool, open: &[PathBuf], read: &dyn Fn(&Bitmap) -> Option<String>) { index.refresh(with_text, open, &|| false, read, &|| {}) }

fn find(index: &CaptureIndex, folder: &Folder, query: &str) -> Vec<String> {
    let all = recent::all(&folder.0, None);
    let mut found: Vec<String> = index.find(&all, query).iter().map(|f| f.path.file_stem().unwrap().to_string_lossy().into_owned()).collect();
    found.sort();
    found
}

fn cache(folder: &Folder) -> String { fs::read_to_string(folder.at("index.json")).unwrap() }

fn modify(path: &Path, time: SystemTime) { fs::File::options().write(true).open(path).unwrap().set_modified(time).unwrap(); }

#[test]
fn words_tags_names_and_dates_are_found() {
    let folder = Folder::new();
    capture(&folder, "facture", &[" Comptabilité ", "comptabilité", ""]);
    capture(&folder, "CROW_2026-03-14_101500", &[]);
    capture(&folder, "plan", &[]);
    let index = index(&folder);
    let read = Cell::new(0);
    refresh(&index, true, &[], &|_| { read.set(read.get() + 1); Some(["Réseau local", "Œuvre", "Écran"][read.get() - 1].into()) });

    assert_eq!(find(&index, &folder, "reseau LOCAL").len(), 1);
    assert_eq!(find(&index, &folder, "oeuvre").len(), 1);
    assert_eq!(find(&index, &folder, "compta"), ["facture"]);
    assert_eq!(find(&index, &folder, "mars 2026"), ["CROW_2026-03-14_101500"]);
    assert_eq!(find(&index, &folder, "plan"), ["plan"]);
    assert!(find(&index, &folder, "reseau oeuvre").is_empty()); // tous les mots, dans la même capture
    assert_eq!(find(&index, &folder, "  ").len(), 3);
    assert_eq!(index.tags(), ["Comptabilité"]);
}

#[test]
fn a_file_from_elsewhere_neither_breaks_the_search_nor_holds_the_index() {
    let folder = Folder::new();
    capture(&folder, "piège", &["a\u{fffe}b"]);
    write(&folder, "lourd", |d| {
        let lenses = (0..101).map(|_| std::sync::Arc::new(Annotation::lens_over(pt(0.0, 0.0), pt(9.0, 9.0), 2.0, Style::new(Color::RED, 1.0)))).collect();
        Document { items: lenses, ..d }
    });
    capture(&folder, "mémoire", &[]);
    capture(&folder, "bon", &[]);
    let index = index(&folder);
    let read = Cell::new(0);
    let reader = |_: &Bitmap| { read.set(read.get() + 1); if read.get() == 1 { panic!("plus de mémoire") } Some("mot".into()) };
    refresh(&index, true, &[], &reader);
    assert_eq!(read.get(), 3); // jamais « lourd »
    assert_eq!(find(&index, &folder, "mot").len(), 2);
    assert_eq!(find(&index, &folder, "piege").len(), 1);
    refresh(&index, true, &[], &reader);
    assert_eq!(read.get(), 3); // rien n'est repris
}

#[test]
fn turning_text_off_stops_the_reading_under_way() {
    let folder = Folder::new();
    for name in ["a", "b", "c"] { capture(&folder, name, &[]); }
    let index = index(&folder);
    let read = Cell::new(0);
    refresh(&index, true, &[], &|_| {
        read.set(read.get() + 1);
        refresh(&index, false, &[], &|_| unreachable!()); // rend aussitôt la main
        Some("secret".into())
    });
    assert_eq!(read.get(), 1);
    assert!(find(&index, &folder, "secret").is_empty());
    assert!(!cache(&folder).contains("secret"));
}

#[test]
fn only_new_or_changed_captures_are_read_again() {
    let folder = Folder::new();
    let (a, b) = (capture(&folder, "a", &[]), capture(&folder, "b", &[]));
    let read = Cell::new(0);
    let reader = |_: &Bitmap| { read.set(read.get() + 1); Some("mot".into()) };
    refresh(&index(&folder), true, &[], &reader);
    assert_eq!(read.get(), 2);

    let again = index(&folder); // au lancement suivant
    modify(&a, SystemTime::now() + Duration::from_secs(60));
    fs::remove_file(&b).unwrap();
    refresh(&again, true, &[], &reader);
    assert_eq!(read.get(), 3);
    assert!(again.get(&b).is_none());

    fs::write(folder.at("index.json"), "{ abîmé").unwrap(); // l'index se refait
    let lost = index(&folder);
    refresh(&lost, true, &[], &reader);
    assert_eq!(find(&lost, &folder, "mot").len(), 1);
}

/// L'éditeur enregistre sans cesse : relire l'image à chaque fois occuperait le poste pour rien.
#[test]
fn an_open_capture_is_read_once_until_it_is_closed() {
    let folder = Folder::new();
    let a = capture(&folder, "a", &["avant"]);
    let open = [a.clone()];
    let index = index(&folder);
    let read = Cell::new(0);
    let reader = |_: &Bitmap| { read.set(read.get() + 1); Some(format!("texte{}", read.get())) };
    refresh(&index, true, &open, &reader);
    assert_eq!(read.get(), 1); // une capture neuve se cherche tout de suite
    for i in 1..=3 {
        capture(&folder, "a", &["avant", &format!("note{i}")]);
        modify(&a, SystemTime::now() + Duration::from_secs(60 * i));
        refresh(&index, true, &open, &reader);
        assert_eq!(find(&index, &folder, &format!("note{i} texte1")).len(), 1); // ses étiquettes suivent
    }
    assert_eq!(read.get(), 1);
    refresh(&index, true, &[], &reader);
    assert_eq!(read.get(), 2);
    assert_eq!(find(&index, &folder, "note3 texte2").len(), 1);
}

/// L'éditeur n'écrit un masque que deux secondes plus tard : une lecture faite entre-temps retrouverait ce qu'il cache.
#[test]
fn masked_text_leaves_the_index_before_the_file_is_written() {
    let folder = Folder::new();
    let a = capture(&folder, "a", &["note"]);
    let open = [a.clone()];
    let index = index(&folder);
    let read = Cell::new(0);
    let text = Cell::new("secret");
    let reader = |_: &Bitmap| { read.set(read.get() + 1); Some(text.get().to_string()) };
    refresh(&index, true, &open, &reader);
    assert_eq!(find(&index, &folder, "secret").len(), 1);

    index.forget(&a);
    assert!(find(&index, &folder, "secret").is_empty());
    assert_eq!(find(&index, &folder, "note").len(), 1);
    refresh(&index, true, &open, &reader); // le fichier est encore l'ancien
    assert!(find(&index, &folder, "secret").is_empty());
    assert!(!cache(&folder).contains("secret"));

    capture(&folder, "a", &["suite"]);
    refresh(&index, true, &open, &reader);
    assert_eq!(find(&index, &folder, "suite").len(), 1);
    assert_eq!(read.get(), 1); // aucune relecture tant que l'éditeur est ouvert

    text.set("public");
    refresh(&index, true, &[], &reader);
    assert_eq!(read.get(), 2);
    assert_eq!(find(&index, &folder, "suite public").len(), 1);
}

#[test]
fn a_mask_put_during_the_first_reading_wins() {
    let folder = Folder::new();
    let a = capture(&folder, "a", &[]);
    let first = index(&folder);
    refresh(&first, true, &[], &|_| { first.forget(&a); Some("secret".into()) }); // l'éditeur s'est ouvert depuis : cette lecture ne le sait pas
    assert!(find(&first, &folder, "secret").is_empty());
    assert!(!cache(&folder).contains("secret"));

    let next = index(&folder); // CROW arrêté avant la fermeture : relue au lancement
    refresh(&next, true, &[], &|_| Some("public".into()));
    assert_eq!(find(&next, &folder, "public").len(), 1);
}

#[test]
fn text_is_forgotten_when_the_user_refuses() {
    let folder = Folder::new();
    capture(&folder, "a", &["note"]);
    refresh(&index(&folder), true, &[], &|_| Some("secret".into()));
    let index = index(&folder);
    assert_eq!(find(&index, &folder, "secret").len(), 1);
    refresh(&index, false, &[], &|_| unreachable!());
    assert!(find(&index, &folder, "secret").is_empty());
    assert_eq!(find(&index, &folder, "note").len(), 1);
    assert!(!cache(&folder).contains("secret"));
}

#[test]
fn masked_text_never_reaches_the_index() {
    let folder = Folder::new();
    write(&folder, "m", |d| Document { items: vec![Annotation::redaction(pt(0.0, 0.0), pt(60.0, 30.0), Style::new(Color::BLACK, 0.0)).into()], ..d });
    let seen = Cell::new(0);
    refresh(&index(&folder), true, &[], &|image| { seen.set(image.pixel(30, 15)); Some(String::new()) });
    assert_eq!(seen.get(), 0xFF00_0000);
}

#[test]
fn a_word_is_found_among_a_thousand_captures_at_once() {
    let folder = Folder::new();
    let all: Vec<SavedCapture> = (0..1000).map(|i| SavedCapture { path: folder.at(&format!("{i}.crow")), taken: Moment::new(2026, 12, 19, 0, 0, 0).plus_seconds(-86400.0 * i as f64), named: false, written: UNIX_EPOCH }).collect();
    let page = "mot de passe oublié sur la page ".repeat(60);
    let saved: serde_json::Map<String, serde_json::Value> = (0..1000)
        .map(|i| (format!("{i}.crow"), serde_json::json!({ "Written": "1970-01-01T00:00:00Z", "Tags": [], "Guide": null, "Text": format!("{page}{}", if i == 712 { "perroquet" } else { "" }) })))
        .collect();
    fs::write(folder.at("index.json"), serde_json::json!({ "Version": 1, "Captures": saved }).to_string()).unwrap();
    let watch = Instant::now();
    let index = index(&folder);
    let found = index.find(&all, "Perroquet");
    assert_eq!(found.iter().map(|f| f.path.clone()).collect::<Vec<_>>(), [folder.at("712.crow")]);
    assert!(watch.elapsed() < Duration::from_secs(5), "{:?}", watch.elapsed()); // NFR : dix secondes, chargement de l'index compris
}

/// Le fichier ci-dessous sort de `System.Text.Json` avec l'`IndexEntry` du C# : les deux versions partagent l'index.
#[test]
fn the_index_of_the_csharp_version_is_reused_and_stays_readable_by_it() {
    let folder = Folder::new();
    let time = |ticks: u32| UNIX_EPOCH + Duration::new(1_800_000_000, ticks * 100);
    modify(&capture(&folder, "Réseau", &[]), time(1_234_567));
    modify(&capture(&folder, "b", &[]), time(1_234_500));
    fs::write(folder.at("index.json"), r#"{"Version":1,"Captures":{"R\u00E9seau.crow":{"Written":"2027-01-15T08:00:00.1234567Z","Tags":["\u00E9t\u00E9","a\u003Cb\u003E"],"Guide":"Guide \u00AB \u00E9 \u00BB","Text":"\u0152uvre \u0027x\u0027 \u002B 1"},"b.crow":{"Written":"2027-01-15T08:00:00.12345Z","Tags":[],"Guide":null,"Text":null},"c.crow":{"Written":"0001-01-01T00:00:00","Tags":[],"Guide":null,"Text":""}}}"#).unwrap();
    let index = index(&folder);
    assert_eq!(find(&index, &folder, "oeuvre ete guide"), ["Réseau"]);
    let read = Cell::new(0);
    refresh(&index, true, &[], &|_| { read.set(read.get() + 1); Some("lu".into()) });
    assert_eq!(read.get(), 1); // « b » seulement, dont le texte manquait ; les dates concordent au dix-millionième
    let saved: serde_json::Value = serde_json::from_str(&cache(&folder)).unwrap();
    assert_eq!(saved["Version"], 1);
    assert_eq!(saved["Captures"]["Réseau.crow"]["Written"], "2027-01-15T08:00:00.1234567Z");
    assert_eq!(saved["Captures"]["b.crow"]["Written"], "2027-01-15T08:00:00.12345Z");
    assert_eq!(saved["Captures"]["b.crow"]["Text"], "lu");
    assert!(saved["Captures"].get("c.crow").is_none()); // plus de fichier
}

/// Empreinte de ce que donne `CaptureIndex.Fold` (.NET 10) sur le latin, le grec, le cyrillique et leurs accents.
#[test]
fn folding_matches_the_csharp_version() {
    let mut hash = 14695981039346656037u64;
    for range in [0x20..0x250u32, 0x300..0x370, 0x370..0x400, 0x400..0x460, 0x1E00..0x1F00, 0x2019..0x201A] {
        for c in range.filter_map(char::from_u32) {
            for b in fold(&format!("x{c}")).bytes() { hash = (hash ^ b as u64).wrapping_mul(1099511628211); }
        }
    }
    assert_eq!(hash, 0x5586dd509e124e1d);
    assert_eq!(fold("L’Été\tDU Cœur, İzmir"), "l'ete du coeur, izmir");
    assert_eq!(fold("e\u{301}"), "e"); // texte déjà décomposé
}

// --- Captures récentes ---

fn names(found: &[SavedCapture]) -> Vec<String> { found.iter().map(|c| c.path.file_name().unwrap().to_string_lossy().into_owned()).collect() }

#[test]
fn history_is_ordered_by_capture_date() {
    let folder = Folder::new();
    assert!(recent::all(&folder.at("absent"), None).is_empty());
    for name in ["CROW_2026-12-18_090000", "CROW_2026-12-19_080000", "CROW_2026-12-19_080000_2", "CROW_2026-12-19_070000", "Facture"] {
        fs::write(folder.at(&format!("{name}.crow")), []).unwrap();
    }
    modify(&folder.at("Facture.crow"), UNIX_EPOCH + Duration::from_secs(Moment::new(2026, 12, 18, 12, 0, 0).unix() as u64));
    let found = recent::all(&folder.0, None);
    // Par date de capture ; renommée, par date du fichier.
    assert_eq!(names(&found), ["CROW_2026-12-19_080000_2.crow", "CROW_2026-12-19_080000.crow", "CROW_2026-12-19_070000.crow", "Facture.crow", "CROW_2026-12-18_090000.crow"]);
    assert!(found[0].named && !found[3].named);
}

#[test]
fn history_shows_videos_with_the_captures() {
    let folder = Folder::new();
    let films = folder.at("films");
    fs::write(folder.at("CROW_2026-12-19_080000.crow"), []).unwrap();
    assert_eq!(recent::all(&folder.0, Some(&films)).len(), 1); // dossier des vidéos pas encore créé
    fs::create_dir(&films).unwrap();
    for name in ["CROW_2026-12-19_090000.mp4", "CROW_2026-12-19_090000_coupée.mp4", "CROW_2026-12-19_070000.mp4", "CROW_2026-12-19_100000.part.mp4", "CROW_2026-12-19_100000.tmp.mp4", "CROW_2026-12-19_090000_coupée.mp4.tmp.mp4", "CROW_2026-12-19_090000.gif"] {
        fs::write(films.join(name), []).unwrap();
    }
    let found = recent::all(&folder.0, Some(&films));
    assert_eq!(names(&found), ["CROW_2026-12-19_090000_coupée.mp4", "CROW_2026-12-19_090000.mp4", "CROW_2026-12-19_080000.crow", "CROW_2026-12-19_070000.mp4"]);
    assert_eq!(found.iter().map(|c| recent::is_video(&c.path)).collect::<Vec<_>>(), [true, true, false, true]);
}

#[test]
fn recent_lists_the_last_ten() {
    let folder = Folder::new();
    assert!(recent::list(&folder.at("absent")).is_empty());
    let project = |i| folder.at(&format!("CROW_2026-12-19_0000{i:02}.crow"));
    for i in 0..12 {
        fs::write(project(i), []).unwrap();
        modify(&project(i), UNIX_EPOCH + Duration::from_secs(1_700_000_000 + i * 60));
    }
    fs::write(folder.at("x.crow.open"), []).unwrap();
    fs::write(folder.at("y.crow.1234.tmp"), []).unwrap();
    assert_eq!(recent::list(&folder.0), (2..12).rev().map(project).collect::<Vec<_>>());
    assert!(recent::interrupted(&folder.0).is_empty()); // marqueur sans projet
    assert_eq!(fs::read_dir(&folder.0).unwrap().count(), 12);
    fs::write(recent::marker_of(&project(3)), []).unwrap();
    assert_eq!(recent::interrupted(&folder.0), [project(3)]); // arrêt brutal
    assert!(recent::interrupted(&folder.0).is_empty());

    assert_eq!(recent::title(&folder.at("CROW_2026-12-19_010203_2.crow")), "19/12/2026 01:02");
    assert_eq!(recent::title(&folder.at("CROW_2026-12-19_010203_coupée_2.mp4")), "19/12/2026 01:02, coupée 2");
    assert_eq!(recent::title(&folder.at("Facture.crow")), "Facture");
    assert_eq!(recent::long_date(Moment::new(2026, 3, 14, 0, 0, 0)), "samedi 14 mars 2026");
}

#[test]
fn a_new_name_is_never_taken_twice() {
    let folder = Folder::new();
    let captured = Moment::new(2026, 12, 19, 1, 2, 3);
    let first = recent::new_path(&folder.0, captured);
    assert_eq!(first, folder.at("CROW_2026-12-19_010203.crow"));
    fs::write(recent::marker_of(&first), []).unwrap(); // nom déjà réservé
    assert_eq!(recent::new_path(&folder.0, captured), folder.at("CROW_2026-12-19_010203_2.crow"));
}

// --- Guides ---

fn save_step(path: &Path, shot: &StepShot, id: Guid, number: i32) {
    let step = GuideStep { id, title: "Mon guide".into(), number, text: String::new() };
    project::write(path, &guides::document(shot, Moment::now(), step), &shot.image, &shot.image.to_png()).unwrap();
}

#[test]
fn a_guide_stops_at_the_last_number_a_capture_can_bear() {
    let folder = Folder::new();
    let id = Guid::new();
    let shot = StepShot { image: plain(0xFFFF_FFFF, 8, 8), at: pt(4.0, 4.0), target: None, right: false };
    for i in 0..GuideStep::MAX_STEPS + 3 { save_step(&folder.at(&format!("{i:03}.crow")), &shot, id, 7); }
    assert_eq!(guides::find(&folder.0, id).len(), GuideStep::MAX_STEPS as usize);
}

#[test]
fn eight_steps_become_a_guide_in_order_and_safe_to_open() {
    let folder = Folder::new();
    let id = Guid::new();
    for i in (1..=8).rev() { // écrits à l'envers : c'est le numéro qui compte
        let shot = StepShot { image: plain(0xFFFF_FFFF, 80, 60), at: pt(40.0, 30.0), target: Some(format!("Bouton {i}")), right: false };
        save_step(&folder.at(&format!("{}.crow", 9 - i)), &shot, id, i);
    }
    capture(&folder, "autre", &[]);
    fs::write(folder.at("abime.crow"), "x").unwrap();

    let found = guides::find(&folder.0, id);
    assert_eq!(found.iter().map(|f| f.1.text.clone()).collect::<Vec<_>>(), (1..=8).map(|i| format!("Cliquez sur « Bouton {i} ».")).collect::<Vec<_>>());
    let ring = &project::document(&found[0].0).unwrap().items[0];
    assert!(ring.style.shadow && ring.style.thickness == 6.0);
    let mut read: Vec<(String, Bitmap)> = found.iter().map(|(path, step)| (step.text.clone(), project::read(path).unwrap().image)).collect();
    read[0].0 = "<script>alert(1)</script>\r\n\"&\"".into();

    let (html, md) = (folder.at("g.html"), folder.at("mon guide.md"));
    guides::write_html(&html, "Titre <b>", &read).unwrap();
    let page = fs::read_to_string(html).unwrap();
    assert_eq!(page.matches("<li>").count(), 8);
    assert_eq!(page.matches("data:image/png;base64,iVBORw0KGgo").count(), 8);
    assert!(!page.contains("<script"));
    assert!(page.contains("&lt;script&gt;alert(1)&lt;/script&gt;<br>&quot;&amp;&quot;"));
    assert!(page.contains("Titre &lt;b&gt;") && page.contains("alt=\"&#201;tape 8\" width=\"80\" height=\"60\""));

    guides::write_markdown(&md, "Titre", &read).unwrap();
    let text = fs::read_to_string(md).unwrap();
    assert!(text.contains(r"\<script\>"));
    assert!(text.contains("](mon%20guide-images/etape-08.png)"));
    assert_eq!(fs::read_dir(folder.at("mon guide-images")).unwrap().count(), 8);
}
