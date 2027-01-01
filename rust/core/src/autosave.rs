//! Enregistre un projet ouvert deux secondes après une modification. Un fichier marqueur le signale ouvert : présent au démarrage, il trahit un arrêt brutal.
//!
//! L'écriture a son propre fil, un seul à la fois : toute autre demande l'attend. L'horloge est celle de l'appelant.
use crate::{Bitmap, Document, Fault, Png, Result, export, history::same, log, project, recent::marker_of};
use std::{fs, io, path::{Path, PathBuf}, sync::Arc, thread::{self, JoinHandle}, time::{Duration, Instant}};

pub const DELAY: Duration = Duration::from_secs(2);

type Outcome = (Arc<Document>, Png, Result<()>);

pub struct AutoSave {
    path: PathBuf,
    image: Bitmap,
    /// Fichier de l'image d'origine. Aucun avant la première écriture d'une nouvelle capture : il se fait dans l'autre fil.
    png: Option<Png>,
    written: Option<Arc<Document>>,
    due: Option<Instant>,
    writing: Option<JoinHandle<Outcome>>,
}

impl AutoSave {
    /// `png` : celui du projet ouvert depuis ce fichier. Sans lui, la capture est nouvelle, et enregistrée tout de suite.
    pub fn new(path: PathBuf, document: Arc<Document>, image: Bitmap, png: Option<Vec<u8>>) -> AutoSave {
        // Sans marqueur, il ne manque que la reprise après un arrêt brutal.
        marked(fs::create_dir_all(path.parent().unwrap_or(Path::new(""))).and_then(|()| fs::write(marker_of(&path), [])));
        let mut save = AutoSave { path, image, png: png.map(Png::new), written: None, due: None, writing: None };
        if save.png.is_some() { save.written = Some(document); } else { save.start(document); }
        save
    }

    /// Après chaque geste. Le délai court depuis la première modification, pas la dernière : annoter sans pause n'empêche pas d'enregistrer.
    pub fn changed(&mut self, now: Instant, latest: impl FnOnce() -> Arc<Document>) {
        if self.due.is_none() && !self.is_written(&latest()) { self.due = Some(now + DELAY); }
    }

    /// Il y a encore à écrire, ou un résultat à lire : appeler [`AutoSave::tick`] de temps en temps.
    pub fn pending(&self) -> bool { self.due.is_some() || self.writing.is_some() }

    /// Lance l'écriture venue à terme, sans l'attendre. Rend le résultat de la précédente dès qu'il est connu ; après un échec, un nouvel essai suit.
    pub fn tick(&mut self, now: Instant, latest: impl FnOnce() -> Arc<Document>) -> Option<Result<()>> {
        let report = if self.writing.as_ref().is_some_and(|w| w.is_finished()) { self.wait() } else { None };
        if matches!(report, Some(Err(_))) { self.due.get_or_insert(now + DELAY); }
        if self.writing.is_none() && self.due.is_some_and(|due| now >= due) {
            self.due = None;
            let document = latest();
            if !self.is_written(&document) { self.start(document); }
        }
        report
    }

    /// À la fermeture : ne rend la main qu'une fois ce document sur le disque, ou l'échec connu.
    pub fn save_now(&mut self, latest: Arc<Document>) -> Result<()> {
        self.due = None;
        self.wait(); // un échec de celle-ci ne compte plus : la suivante écrit tout
        if self.is_written(&latest) { return Ok(()); }
        let done = write(&self.path, latest, &self.image, self.png.take());
        self.finish(done)
    }

    /// Remplace aussi l'image d'origine. En cas d'échec, le fichier garde l'ancienne.
    pub fn replace(&mut self, document: Arc<Document>, image: Bitmap) -> Result<()> {
        self.wait();
        let old = (std::mem::replace(&mut self.image, image), self.png.take(), self.written.take()); // à écrire même si le document est égal : lui ne dit pas que l'image a changé
        let due = self.due;
        let done = self.save_now(document);
        if done.is_err() { (self.image, self.png, self.written) = old; self.due = due; }
        done
    }

    /// Le projet n'est plus ouvert. Rien n'est écrit ensuite : le fichier peut être supprimé ou déplacé.
    pub fn release(mut self) {
        self.wait();
        marked(fs::remove_file(marker_of(&self.path)));
    }

    fn is_written(&self, document: &Document) -> bool { self.written.as_ref().is_some_and(|w| same(w, document)) }

    fn start(&mut self, document: Arc<Document>) {
        let (path, image, png) = (self.path.clone(), self.image.clone(), self.png.clone());
        self.writing = Some(thread::spawn(move || write(&path, document, &image, png)));
    }
    fn wait(&mut self) -> Option<Result<()>> {
        let done = self.writing.take()?.join();
        Some(done.map_err(|_| Fault::Damaged("Écriture interrompue.")).and_then(|done| self.finish(done)))
    }
    fn finish(&mut self, (document, png, done): Outcome) -> Result<()> {
        self.png = Some(png);
        match &done { Ok(()) => self.written = Some(document), Err(e) => log::error("Sauvegarde automatique", e) }
        done
    }
}

fn marked(done: io::Result<()>) { if let Err(e) = done { log::error("Marqueur de session", &e); } }

fn write(path: &Path, document: Arc<Document>, image: &Bitmap, png: Option<Png>) -> Outcome {
    let png = png.unwrap_or_else(|| Png::new(export::png(image)));
    let done = project::write(path, &document, image, png.bytes());
    (document, png, done)
}
