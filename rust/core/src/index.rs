//! Recherche dans les captures (LIB-04, LIB-05). Les fichiers font foi : l'index se refait s'il est perdu.
//! Même fichier d'index que les versions en C#, jusqu'à la 0.5.12 : il se relit après la mise à jour.
use crate::{Bitmap, Document, Fault, Moment, export, project, recent::{self, SavedCapture}, render};
use serde::{Deserialize, Serialize};
use std::{
    collections::{BTreeMap, HashSet},
    fs,
    panic::{AssertUnwindSafe, catch_unwind},
    path::{Path, PathBuf},
    sync::{Arc, Mutex, MutexGuard, OnceLock, PoisonError},
    thread,
    time::{Duration, SystemTime, UNIX_EPOCH},
};

const VERSION: i32 = 1;
const MAX_TEXT: usize = 20_000; // en unités UTF-16, comme le C#
const MAX_CACHE: u64 = 100 << 20;
const NEVER: &str = "0001-01-01T00:00:00"; // date d'une entrée oubliée : toujours relue une fois fermée

/// Ce que l'on sait d'une capture sans la rouvrir.
#[derive(Debug, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct IndexEntry {
    /// Date du fichier lu, écrite comme le C# : une autre date, et il faut le relire.
    #[serde(default = "never")]
    pub written: String,
    pub tags: Vec<String>,
    #[serde(default)]
    pub guide: Option<String>,
    /// Texte de l'image finale : ce qu'un masque cache n'y est pas. `None` s'il n'a pas été lu.
    #[serde(default)]
    pub text: Option<String>,
    #[serde(skip)]
    folded: OnceLock<String>,
}

fn never() -> String { NEVER.into() }

impl IndexEntry {
    fn new(written: String, tags: Vec<String>, guide: Option<String>, text: Option<String>) -> Arc<IndexEntry> { Arc::new(IndexEntry { written, tags, guide, text, folded: OnceLock::new() }) }
    /// Prêt pour la recherche.
    fn folded(&self) -> &str { self.folded.get_or_init(|| fold(&format!("{} {} {}", self.tags.join(" "), self.guide.as_deref().unwrap_or(""), self.text.as_deref().unwrap_or("")))) }
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Saved<E> {
    version: i32,
    captures: BTreeMap<String, E>,
}

/// Par nom de fichier sans égard à la casse : le nom tel qu'écrit, et ce que l'on en sait.
type Entries = BTreeMap<String, (String, Arc<IndexEntry>)>;

#[derive(Default)]
struct State {
    entries: Option<Entries>,
    open: HashSet<String>,
    running: bool,
    again: bool,
    with_text: bool,
    stale: bool, // le cache contient encore ce qui vient d'être oublié
    forgotten: u32,
}

pub struct CaptureIndex {
    folder: PathBuf,
    cache: PathBuf,
    state: Mutex<State>,
}

fn name_of(path: &Path) -> String { path.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default() }

/// La date d'écriture comme `System.Text.Json` écrit un `DateTime` universel.
fn written(time: SystemTime) -> String {
    let since = time.duration_since(UNIX_EPOCH).unwrap_or_default();
    let mut text = Moment::new(1970, 1, 1, 0, 0, 0).plus_seconds(since.as_secs() as f64).to_string();
    let part = since.subsec_nanos() / 100;
    if part != 0 { text = format!("{text}.{}", format!("{part:07}").trim_end_matches('0')); }
    text + "Z"
}

/// Arrête le passage en cours même si une fonction de l'appelant panique.
struct Running<'a>(&'a CaptureIndex);
impl Drop for Running<'_> { fn drop(&mut self) { if thread::panicking() { self.0.state().running = false; } } }

impl CaptureIndex {
    /// `folder` : les captures. `cache` : fichier de l'index, d'une fois sur l'autre.
    pub fn new(folder: impl Into<PathBuf>, cache: impl Into<PathBuf>) -> CaptureIndex { CaptureIndex { folder: folder.into(), cache: cache.into(), state: Mutex::default() } }

    fn state(&self) -> MutexGuard<'_, State> { self.state.lock().unwrap_or_else(PoisonError::into_inner) }

    fn entries<'a>(&self, state: &'a mut State) -> &'a mut Entries { state.entries.get_or_insert_with(|| self.load().unwrap_or_default()) }

    fn load(&self) -> Option<Entries> {
        if fs::metadata(&self.cache).ok()?.len() >= MAX_CACHE { return None; }
        let saved: Saved<IndexEntry> = serde_json::from_slice(&fs::read(&self.cache).ok()?).ok()?;
        if saved.version != VERSION { return None; }
        let count = saved.captures.len();
        let entries: Entries = saved.captures.into_iter().map(|(name, e)| (name.to_lowercase(), (name, Arc::new(e)))).collect();
        (entries.len() == count).then_some(entries) // deux noms qui ne diffèrent que par la casse : fichier abîmé
    }

    fn save(&self) {
        let json = {
            let mut state = self.state();
            let captures = self.entries(&mut state).values().map(|(name, e)| (name.clone(), &**e)).collect();
            serde_json::to_vec(&Saved { version: VERSION, captures })
        };
        if let Ok(json) = json { let _ = export::write(&self.cache, &json); } // sinon l'index se refera
    }

    /// Met l'index à jour, une seule fois à la fois : un appel pendant un autre le fait seulement recommencer. À appeler hors du fil d'interface.
    ///
    /// `with_text` : lire aussi le texte des images ; le dernier choix vaut aussitôt, même pendant une lecture.
    /// `open` : captures ouvertes dans un éditeur, enregistrées sans cesse : leurs étiquettes sont suivies, leur texte n'est relu qu'à la fermeture.
    /// `busy` : attendre, une vidéo ou une capture est en cours. `read` : lit le texte d'une image, `None` s'il n'y arrive pas.
    /// `changed` : une capture de plus est connue.
    pub fn refresh(&self, with_text: bool, open: &[PathBuf], busy: &dyn Fn() -> bool, read: &dyn Fn(&Bitmap) -> Option<String>, changed: &dyn Fn()) {
        {
            let mut state = self.state();
            state.with_text = with_text;
            state.open = open.iter().map(|p| name_of(p).to_lowercase()).collect();
            if state.running { state.again = true; return; }
            state.running = true;
        }
        let _running = Running(self);
        loop {
            self.state().again = false;
            self.update(busy, read, changed);
            let mut state = self.state();
            if !state.again { state.running = false; return; }
        }
    }

    /// Oublie tout de suite le texte d'une capture ouverte, dont l'image ou les masques changent. Il reste vide jusqu'à la fermeture : d'ici là, le fichier peut encore montrer ce qui vient d'être caché.
    pub fn forget(&self, path: &Path) {
        let (name, mut state) = (name_of(path), self.state());
        let key = name.to_lowercase();
        let entries = self.entries(&mut state);
        let (name, tags, guide) = entries.get(&key).map_or((name, vec![], None), |(n, e)| (n.clone(), e.tags.clone(), e.guide.clone()));
        entries.insert(key.clone(), (name, IndexEntry::new(never(), tags, guide, Some(String::new()))));
        state.open.insert(key);
        state.stale = true;
        state.forgotten += 1;
    }

    fn update(&self, busy: &dyn Fn() -> bool, read: &dyn Fn(&Bitmap) -> Option<String>, changed: &dyn Fn()) {
        let with_text = self.state().with_text;
        let found = recent::all(&self.folder, None);
        let names: HashSet<String> = found.iter().map(|f| name_of(&f.path).to_lowercase()).collect();
        let mut dirty = {
            let mut state = self.state();
            let mut dirty = std::mem::take(&mut state.stale);
            let entries = self.entries(&mut state);
            let before = entries.len();
            entries.retain(|key, _| names.contains(key));
            dirty |= entries.len() != before;
            if !with_text {
                for (_, e) in entries.values_mut() {
                    if e.text.as_ref().is_some_and(|t| !t.is_empty()) { // l'utilisateur n'en veut plus
                        *e = IndexEntry::new(e.written.clone(), e.tags.clone(), e.guide.clone(), None);
                        dirty = true;
                    }
                }
            }
            dirty
        };
        let mut unsaved = 0;
        for file in &found { // les plus récentes d'abord
            if with_text != self.state().with_text { break; } // choix changé : tout reprendre, ce que refresh fait aussitôt
            let (name, date) = (name_of(&file.path), written(file.written));
            let key = name.to_lowercase();
            let (before, edited, mark) = {
                let mut state = self.state();
                let (edited, mark) = (state.open.contains(&key), state.forgotten);
                (self.entries(&mut state).get(&key).map(|e| e.1.clone()), edited, mark)
            };
            let complete = before.as_ref().filter(|e| e.text.is_some() || !with_text);
            if complete.is_some_and(|e| e.written == date) { continue; }
            while busy() { thread::sleep(Duration::from_secs(1)); }
            let entry = match complete { Some(e) if edited => labelled(&file.path, e), _ => read_entry(file, date, with_text, read) };
            let Some(entry) = entry else { continue };
            {
                let mut state = self.state();
                if mark != state.forgotten { state.again = true; continue; } // lue avant l'oubli : peut-être l'ancien texte
                self.entries(&mut state).insert(key, (name, entry));
            }
            dirty = true;
            changed();
            unsaved += 1;
            if unsaved % 25 == 0 { self.save(); }
        }
        if dirty { self.save(); }
    }

    pub fn get(&self, path: &Path) -> Option<Arc<IndexEntry>> {
        let mut state = self.state();
        self.entries(&mut state).get(&name_of(path).to_lowercase()).map(|e| e.1.clone())
    }

    /// Étiquettes déjà données, les plus courantes d'abord.
    pub fn tags(&self) -> Vec<String> {
        let mut groups: BTreeMap<String, (usize, String)> = BTreeMap::new();
        {
            let mut state = self.state();
            for tag in self.entries(&mut state).values().flat_map(|(_, e)| &e.tags) {
                groups.entry(tag.to_lowercase()).or_insert_with(|| (0, tag.clone())).0 += 1;
            }
        }
        let mut groups: Vec<(usize, String)> = groups.into_values().collect();
        groups.sort_by_cached_key(|(count, tag)| (std::cmp::Reverse(*count), fold(tag), tag.to_lowercase()));
        groups.into_iter().map(|g| g.1).collect()
    }

    /// Captures qui contiennent tous ces mots, dans leur nom, leur date, leurs étiquettes ou leur texte.
    pub fn find<'a>(&self, all: &'a [SavedCapture], query: &str) -> Vec<&'a SavedCapture> {
        let query = fold(query);
        let words: Vec<&str> = query.split(' ').filter(|w| !w.is_empty()).collect();
        all.iter()
            .filter(|f| {
                if words.is_empty() { return true; }
                let name = fold(&format!("{} {}", recent::title(&f.path), recent::long_date(f.taken)));
                let entry = self.get(&f.path);
                let text = entry.as_ref().map_or("", |e| e.folded());
                words.iter().all(|w| name.contains(w) || text.contains(w))
            })
            .collect()
    }
}

fn labels(d: &Document) -> (Vec<String>, Option<String>) { (d.tags.clone().unwrap_or_default(), d.guide.as_ref().map(|g| format!("{} {}", g.title, g.text).trim().to_string())) }

/// Nouvelles étiquettes d'une capture ouverte ; `None` si rien n'a changé. Elle garde sa date : le reste sera relu une fois l'éditeur fermé.
fn labelled(path: &Path, before: &IndexEntry) -> Option<Arc<IndexEntry>> {
    let (tags, guide) = labels(&project::document(path).ok()?); // tenu par l'éditeur : au prochain passage
    (guide != before.guide || tags != before.tags).then(|| IndexEntry::new(before.written.clone(), tags, guide, before.text.clone()))
}

fn read_entry(file: &SavedCapture, date: String, with_text: bool, read: &dyn Fn(&Bitmap) -> Option<String>) -> Option<Arc<IndexEntry>> {
    let empty = |date| Some(IndexEntry::new(date, vec![], None, Some(String::new())));
    // Même une panique : une capture n'arrête pas les autres, et n'est pas relue sans fin.
    let project = match catch_unwind(|| project::read(&file.path)) {
        Ok(Ok(project)) => project,
        Ok(Err(Fault::Io(_))) => return None, // tenu par l'éditeur : au prochain passage
        _ => return empty(date),
    };
    let d = &project.document;
    let text = with_text.then(|| {
        if render::is_heavy(d) { return String::new(); } // personne n'a demandé ce dessin : il ne doit pas occuper le poste
        catch_unwind(AssertUnwindSafe(|| read(&render::finished(d, &project.image)))).ok().flatten().map_or_else(String::new, cut) // retentée seulement si elle change
    });
    let (tags, guide) = labels(d);
    Some(IndexEntry::new(date, tags, guide, text))
}

fn cut(mut text: String) -> String {
    let mut units = 0;
    if let Some((end, _)) = text.char_indices().find(|(_, c)| { units += c.len_utf16(); units > MAX_TEXT }) { text.truncate(end); }
    text
}

/// Lettres accentuées en minuscules, par lettre de base : le latin, le grec et le cyrillique. Relevé sur la version C# (`FormD` de .NET).
const FOLDED: &[(&str, &str)] = &[
    ("'", "’"), (";", "\u{37e}"), ("a", "àáâãäåāăąǎǟǡǻȁȃȧḁạảấầẩẫậắằẳẵặ"), ("ae", "æǣǽ"), ("b", "ḃḅḇ"), ("c", "çćĉċčḉ"), ("d", "ďḋḍḏḑḓ"),
    ("e", "èéêëēĕėęěȅȇȩḕḗḙḛḝẹẻẽếềểễệ"), ("f", "ḟ"), ("g", "ĝğġģǧǵḡ"), ("h", "ĥȟḣḥḧḩḫẖ"), ("i", "ìíîïĩīĭįǐȉȋḭḯỉị"), ("j", "ĵǰ"), ("k", "ķǩḱḳḵ"),
    ("l", "ĺļľḷḹḻḽ"), ("m", "ḿṁṃ"), ("n", "ñńņňǹṅṇṉṋ"), ("o", "òóôõöōŏőơǒǫǭȍȏȫȭȯȱṍṏṑṓọỏốồổỗộớờởỡợ"), ("oe", "œ"), ("p", "ṕṗ"), ("r", "ŕŗřȑȓṙṛṝṟ"),
    ("s", "śŝşšșṡṣṥṧṩ"), ("t", "ţťțṫṭṯṱẗ"), ("u", "ùúûüũūŭůűųưǔǖǘǚǜȕȗṳṵṷṹṻụủứừửữự"), ("v", "ṽṿ"), ("w", "ŵẁẃẅẇẉẘ"), ("x", "ẋẍ"), ("y", "ýÿŷȳẏẙỳỵỷỹ"),
    ("z", "źżžẑẓẕ"), ("\u{a8}", "\u{385}"), ("\u{b7}", "\u{387}"), ("ø", "ǿ"), ("ſ", "ẛ"), ("ʒ", "ǯ"), ("\u{2b9}", "\u{374}"), ("α", "ά"), ("ε", "έ"), ("η", "ή"),
    ("ι", "ΐίϊ"), ("ο", "ό"), ("υ", "ΰϋύ"), ("ω", "ώ"), ("ϒ", "ϓϔ"), ("г", "ѓ"), ("е", "ѐё"), ("и", "йѝ"), ("к", "ќ"), ("у", "ў"), ("і", "ї"),
];

/// Accents qui suivent leur lettre (texte décomposé), et voyelles de l'hébreu et de l'arabe.
fn is_mark(c: char) -> bool {
    matches!(c, '\u{300}'..='\u{36f}' | '\u{483}'..='\u{487}' | '\u{591}'..='\u{5bd}' | '\u{610}'..='\u{61a}' | '\u{64b}'..='\u{65f}' | '\u{1ab0}'..='\u{1aff}' | '\u{1dc0}'..='\u{1dff}' | '\u{20d0}'..='\u{20ff}' | '\u{fe20}'..='\u{fe2f}')
}

/// Sans accents ni majuscules, pour chercher « reseau » et trouver « Réseau ».
pub fn fold(text: &str) -> String {
    let mut plain = String::with_capacity(text.len());
    for c in text.chars().flat_map(char::to_lowercase) {
        if is_mark(c) { continue; }
        if c.is_whitespace() { plain.push(' '); continue; }
        match FOLDED.iter().find(|(_, from)| !c.is_ascii() && from.contains(c)) { Some((to, _)) => plain.push_str(to), None => plain.push(c) }
    }
    plain
}
