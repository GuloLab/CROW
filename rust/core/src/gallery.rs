//! Historique en vignettes : ce qu'il montre, ses rangées par jour et le chemin du clavier. La fenêtre de CROW et la bande de l'éditeur s'en servent.
use crate::{Moment, recent::{self, SavedCapture}, strings};
use std::path::Path;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Only { #[default] All, Captures, Videos }

/// Dossiers lus : celui des vidéos n'est pas ouvert pour rien.
pub fn saved(only: Only, library: &Path, videos: &Path) -> Vec<SavedCapture> {
    let mut all = recent::all(library, (only != Only::Captures).then_some(videos));
    if only == Only::Videos { all.retain(|c| recent::is_video(&c.path)); }
    all
}

/// Captures côte à côte, sous le nom de leur jour pour la première rangée. `first` : rang de la première dans l'historique.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Row { pub day: Option<String>, pub first: usize, pub count: usize }

/// `all` : par date, de la plus récente à la plus ancienne.
pub fn arrange(all: &[SavedCapture], columns: usize, today: Moment) -> Vec<Row> {
    let (mut rows, mut first) = (vec![], 0);
    for day in all.chunk_by(|a, b| a.taken.day() == b.taken.day()) {
        for (i, cells) in day.chunks(columns.max(1)).enumerate() {
            rows.push(Row { day: (i == 0).then(|| day_name(cells[0].taken, today)), first, count: cells.len() });
            first += cells.len();
        }
    }
    rows
}

fn day_name(day: Moment, today: Moment) -> String {
    match today.day() - day.day() {
        0 => strings::TODAY.into(),
        1 => strings::YESTERDAY.into(),
        _ => { let name = recent::long_date(day); let mut c = name.chars(); c.next().map_or_else(String::new, |f| f.to_uppercase().chain(c).collect()) }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Step { Left, Right, Up, Down, PageUp, PageDown, Home, End }

/// Rang de la capture atteinte depuis celle-ci.
pub fn next(rows: &[Row], from: usize, step: Step) -> usize {
    let Some(r) = rows.iter().position(|r| (r.first..r.first + r.count).contains(&from)) else { return from };
    let last = rows.last().map_or(0, |r| r.first + r.count - 1);
    let at = |by: isize| { let row = &rows[r.saturating_add_signed(by).min(rows.len() - 1)]; row.first + (from - rows[r].first).min(row.count - 1) };
    match step {
        Step::Left => from.saturating_sub(1),
        Step::Right => (from + 1).min(last),
        Step::Up => at(-1),
        Step::Down => at(1),
        Step::PageUp => at(-3),
        Step::PageDown => at(3),
        Step::Home => 0,
        Step::End => last,
    }
}

/// Capture voisine, pour prendre la place de celle qu'on supprime : la suivante, sinon la précédente, jamais une vidéo.
pub fn neighbour<'a>(all: &'a [SavedCapture], path: &Path) -> Option<&'a Path> {
    let captures: Vec<&Path> = all.iter().map(|c| &*c.path).filter(|p| !recent::is_video(p)).collect();
    let i = captures.iter().position(|p| *p == path)?;
    captures.get(i + 1).or_else(|| captures.get(i.checked_sub(1)?)).copied()
}

/// Sous son jour, l'heure suffit ; un fichier renommé garde son nom.
pub fn time(path: &Path) -> String { recent::title_with(path, |m| { let (h, n, _) = m.time(); format!("{h:02}:{n:02}") }) }
/// Dans la bande, l'heure suffit pour aujourd'hui.
pub fn label(c: &SavedCapture, today: Moment) -> String { if c.taken.day() == today.day() { time(&c.path) } else { recent::title(&c.path) } }
/// « 1:02 », ou « 1:02:03 » à partir d'une heure.
pub fn clock(length: std::time::Duration) -> String {
    let s = length.as_secs();
    if s < 3600 { format!("{}:{:02}", s / 60, s % 60) } else { format!("{}:{:02}:{:02}", s / 3600, s / 60 % 60, s % 60) }
}
