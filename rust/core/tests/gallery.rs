mod common;
use common::Folder;
use crow_core::{Moment, gallery::{self, Only, Row, Step, arrange, label, neighbour, next, saved, time}, index::CaptureIndex, recent::SavedCapture};
use std::{fs, path::{Path, PathBuf}, time::SystemTime};

fn names(all: &[impl AsRef<Path>]) -> Vec<String> { all.iter().map(|p| p.as_ref().file_name().unwrap().to_string_lossy().into_owned()).collect() }

#[test]
fn history_shows_videos_with_the_captures() {
    let folder = Folder::new();
    let (library, films) = (folder.at("captures"), folder.at("films"));
    fs::create_dir_all(&library).unwrap();
    fs::write(library.join("CROW_2026-12-19_080000.crow"), []).unwrap();
    assert_eq!(saved(Only::All, &library, &films).len(), 1, "dossier des vidéos pas encore créé");
    fs::create_dir_all(&films).unwrap();
    let last = if cfg!(windows) { "CROW_2026-12-19_070000.MP4" } else { "CROW_2026-12-19_070000.mp4" }; // Linux distingue les majuscules
    for name in ["CROW_2026-12-19_090000.mp4", "CROW_2026-12-19_090000_coupée.mp4", last, "CROW_2026-12-19_100000.part.mp4", "CROW_2026-12-19_100000.tmp.mp4", "CROW_2026-12-19_090000.gif"] { fs::write(films.join(name), []).unwrap(); }
    let index = CaptureIndex::new(&library, folder.at("index.json"));
    let of = |only, query: &str| { let all = saved(only, &library, &films); names(&index.find(&all, query).iter().map(|c| c.path.clone()).collect::<Vec<_>>()) };
    assert_eq!(of(Only::All, ""), ["CROW_2026-12-19_090000_coupée.mp4", "CROW_2026-12-19_090000.mp4", "CROW_2026-12-19_080000.crow", last]);
    assert_eq!(of(Only::Captures, ""), ["CROW_2026-12-19_080000.crow"]);
    assert_eq!(of(Only::Videos, "").len(), 3);
    assert_eq!(of(Only::Videos, "coupée"), ["CROW_2026-12-19_090000_coupée.mp4"]);
    assert!(of(Only::Captures, "coupée").is_empty());
    assert_eq!(time(&films.join("CROW_2026-12-19_090000_coupée.mp4")), "09:00, coupée", "distinguée de l'originale");
}

fn item(days: u32, hour: u32) -> SavedCapture { SavedCapture { path: PathBuf::from(format!("{days}-{hour}.crow")), taken: Moment::new(2026, 12, 19 - days, hour, 0, 0), named: true, written: SystemTime::UNIX_EPOCH } }

#[test]
fn history_is_arranged_by_day_and_walked_with_the_keys() {
    let today = Moment::new(2026, 12, 19, 15, 30, 0);
    let mut items: Vec<SavedCapture> = [12, 11, 10, 9, 8].map(|h| item(0, h)).into_iter().chain([item(1, 23), item(3, 10), item(3, 9)]).collect();
    let rows = arrange(&items, 3, today);
    assert_eq!(rows.iter().map(|r| r.count).collect::<Vec<_>>(), [3, 2, 1, 2]);
    let days = |rows: &[Row]| rows.iter().map(|r| r.day.clone().unwrap_or_default()).collect::<Vec<_>>();
    assert_eq!(days(&rows), ["Aujourd'hui", "", "Hier", "Mercredi 16 décembre 2026"]);
    assert_eq!(rows.iter().flat_map(|r| r.first..r.first + r.count).collect::<Vec<_>>(), (0..8).collect::<Vec<_>>());

    let go = |from, step| next(&rows, from, step);
    assert_eq!((go(2, Step::Right), go(3, Step::Left), go(0, Step::Left), go(7, Step::Right)), (3, 2, 0, 7));
    assert_eq!((go(2, Step::Down), go(4, Step::Down), go(5, Step::Up), go(0, Step::PageDown)), (4, 5, 3, 6));
    assert_eq!((go(5, Step::Home), go(1, Step::End), go(7, Step::PageUp)), (0, 7, 1));
    assert_eq!(next(&[], 0, Step::End), 0);

    assert_eq!(days(&arrange(&items, 3, Moment::new(2026, 12, 20, 0, 5, 0))), ["Hier", "", "Vendredi 18 décembre 2026", "Mercredi 16 décembre 2026"]);
    items.clear();
    assert!(arrange(&items, 3, today).is_empty());
}

#[test]
fn the_next_capture_takes_the_place_of_a_deleted_one() {
    let mut all = vec![item(0, 9), item(0, 8), item(0, 7)];
    all.insert(2, SavedCapture { path: "film.mp4".into(), ..item(0, 7) });
    let of = |p: &str| neighbour(&all, Path::new(p)).map(|p| p.to_string_lossy().into_owned());
    assert_eq!((of("0-9.crow").as_deref(), of("0-8.crow").as_deref(), of("0-7.crow").as_deref(), of("absente.crow")), (Some("0-8.crow"), Some("0-7.crow"), Some("0-8.crow"), None));
}

#[test]
fn todays_captures_are_named_by_their_hour() {
    let today = Moment::new(2026, 12, 19, 15, 30, 0);
    let of = |name: &str, day| label(&SavedCapture { path: name.into(), ..item(day, 9) }, today);
    assert_eq!((of("CROW_2026-12-19_090500.crow", 0), of("CROW_2026-12-18_090500.crow", 1), of("Facture.crow", 0)), ("09:05".into(), "18/12/2026 09:05".into(), "Facture".into()));
    assert_eq!(gallery::Only::default(), Only::All);
}

#[test]
fn a_length_shows_hours_only_when_there_are_some() {
    let clock = |s| gallery::clock(std::time::Duration::from_secs(s));
    assert_eq!([clock(0), clock(62), clock(3723)], ["0:00", "1:02", "1:02:03"]);
}
