//! Ce qui entre dans l'éditeur et ce qui en sort : copie, enregistrement, glisser, images ajoutées, purge et données sensibles.
use super::*;
use crate::{overlay::pin, windows::{drag, ocr, shell}};
use crow_core::{Fault, export, picture_import, sensitive, strings::*};

thread_local!(static FILTER: Cell<usize> = const { Cell::new(0) }); // type de fichier choisi la dernière fois

/// « Image PNG|*.png|Image JPG|*.jpg »
fn filters(text: &str) -> Vec<(String, String)> { text.split('|').collect::<Vec<_>>().as_chunks::<2>().0.iter().map(|p| (p[0].into(), p[1].into())).collect() }

impl Editor {
    /// Le document tel qu'il sort, et de quoi en faire l'image dans un autre fil.
    fn flat(&self) -> (Arc<Document>, impl FnOnce() -> Bitmap + Send + 'static) {
        self.let_go();
        self.session.borrow_mut().commit();
        let s = self.session.borrow();
        let (document, image) = (s.document().clone(), s.image().clone());
        (document.clone(), move || render::finished(&document, &image))
    }

    pub(super) fn pin(self: &Rc<Self>) {
        let ((_, flat), path) = (self.flat(), self.path());
        ui::spawn(async move { pin::pin(ui::job(flat).await, &path, None); });
    }

    pub(super) fn copy(self: &Rc<Self>) {
        let ((document, flat), me) = (self.flat(), self.clone());
        ui::spawn(async move { let done = app::copy_image(ui::job(flat).await).await; me.say_about(document, if done { EDITOR_COPIED } else { CLIPBOARD_BUSY_TEXT }); });
    }

    pub(super) fn export(self: &Rc<Self>) {
        let ((document, flat), me, owner, quality) = (self.flat(), self.clone(), self.handle(), app().settings.borrow().jpeg_quality as u32);
        ui::spawn(async move {
            let mut typed = export::file_name(document.captured) + ".png";
            let path = loop {
                let (name, chosen) = (typed, FILTER.get());
                let Some((path, chosen)) = ui::job(move || { shell::start(); shell::pick_save(owner, &name, &filters(EDITOR_SAVE_FILTER), chosen) }).await else { return };
                FILTER.set(chosen);
                if export::is_supported(&path) { break path; }
                typed = app::name_of(&path);
                ui::tell(owner, EDITOR_SAVE, EDITOR_SAVE_FORMAT).await;
            };
            let to = path.clone();
            let done = ui::job(move || export::write(&to, &export::encode(&to, &flat(), quality)?)).await;
            if let Err(e) = &done { log::error("Enregistrement de l'image", e); }
            me.say_about(document, &match done { Ok(()) => format(EDITOR_SAVED, &[&app::name_of(&path)]), Err(Fault::Io(_)) => EDITOR_SAVE_FAILED.into(), Err(_) => EDITOR_SAVE_TOO_BIG.into() });
        });
    }

    /// Glisse l'image vers une autre application. Le bouton est encore enfoncé : Windows mène la suite du geste.
    pub(super) fn give(&self) {
        let (document, flat) = self.flat();
        let folder = app().paths.temp.join(Guid::new().to_string()); // un dossier par geste : le fichier précédent peut être en cours de lecture
        let file = folder.join(export::file_name(document.captured) + ".png");
        self.given.replace(file.clone());
        let written = std::fs::create_dir_all(&folder).and_then(|()| std::fs::write(&file, export::png(&flat())));
        match written {
            Ok(()) => if !drag::file(self.handle(), &file) { let _ = std::fs::remove_dir_all(&folder); },
            Err(e) => { log::error("Glisser-déposer", &e); self.say_about(document, EDITOR_SAVE_FAILED); }
        }
        // Windows a gardé pour lui le relâchement du bouton.
        self.ui.window().dispatch_event(slint::platform::WindowEvent::PointerReleased { position: slint::LogicalPosition::new(-1.0, -1.0), button: PointerEventButton::Left });
        self.ui.window().dispatch_event(slint::platform::WindowEvent::PointerExited);
        self.refresh();
    }

    // --- Images ajoutées

    pub(super) fn choose_pictures(self: &Rc<Self>) {
        let (me, owner) = (self.clone(), self.handle());
        let kinds = picture_import::kinds();
        ui::spawn(async move { let paths = ui::job(move || { shell::start(); shell::pick_many(owner, &[(PICTURE_FILTER.into(), kinds)]) }).await; me.add_pictures(paths).await; });
    }
    /// Fichier déposé sur la fenêtre. L'image de CROW, glissée vers une autre application, ne s'ajoute pas à elle-même.
    pub(super) fn dropped(self: &Rc<Self>, path: &Path) {
        if !picture_import::is_picture(path) || *self.given.borrow() == path { return; }
        let (me, path) = (self.clone(), path.to_owned());
        ui::spawn(async move { me.add_pictures(vec![path]).await; });
    }
    pub(super) fn paste(self: &Rc<Self>) {
        let (me, turn) = (self.clone(), self.turn.get());
        ui::spawn(async move {
            match ui::job(|| app::pasted(picture_import::MAX_SIDE).map(|i| i.map(|i| export::png(&i)))).await {
                Ok(None) => me.say(PICTURE_NONE),
                Ok(Some(png)) => me.add_picture(turn, Ok(png)),
                Err(e) => me.add_picture(turn, Err(e)),
            }
        });
    }
    async fn add_pictures(&self, paths: Vec<PathBuf>) {
        let turn = self.turn.get();
        for path in paths { let png = ui::job(move || app::open_picture(&path, picture_import::MAX_SIDE).map(|i| export::png(&i))).await; self.add_picture(turn, png); }
    }
    fn add_picture(&self, turn: u32, png: Result<Vec<u8>>) {
        if turn != self.turn.get() || self.is_gone() || self.closed.get() { return; } // une autre capture est ouverte depuis
        let middle = self.middle();
        let done = png.and_then(|png| self.session.borrow_mut().insert(png, middle));
        match done { Ok(true) => self.refresh(), Ok(false) => self.say(PICTURE_TOO_MANY), Err(e) => { log::error("Image ajoutée", &e); self.say(app::why_not_added(&e)); } }
    }

    // --- Données cachées

    pub(super) fn ask_purge(self: &Rc<Self>) { let me = self.clone(); ui::spawn(async move { if me.sure(PURGE, PURGE_CONFIRM, false).await { me.purge(); } }); }
    /// Fond tout ce qui est visible dans une image neuve : un texte sous un masque, un flou ou une annotation hors du cadre ne laissent rien non plus.
    fn purge(&self) {
        self.let_go();
        self.session.borrow_mut().commit();
        let (image, old) = { let s = self.session.borrow(); (render::flatten(s.document(), s.image()), s.document().clone()) };
        let purged = Document { finish: old.finish, tags: old.tags.clone(), guide: old.guide.clone(), ..Document::of(&image, old.captured, None) };
        self.say(if self.restart(purged, image) { PURGE_DONE } else { PURGE_FAILED });
        self.focus();
    }
    pub(super) fn ask_renew(self: &Rc<Self>) { let me = self.clone(); ui::spawn(async move { if me.sure(RENEW, RENEW_CONFIRM, true).await { app().renew(me); } }); }
    /// Faux aussi si une autre capture a pris la place de celle-ci pendant la question.
    async fn sure(&self, title: &str, question: &str, yes: bool) -> bool { let turn = self.turn.get(); ui::ask(self.handle(), title, question, yes).await && turn == self.turn.get() && !self.is_gone() && !self.closed.get() }

    /// Cherche les données sensibles de l'image et les cache ; à l'utilisateur de retirer un masque de trop (WRT-24).
    pub(super) fn suggest(self: &Rc<Self>) {
        self.let_go();
        self.session.borrow_mut().commit();
        let (me, turn) = (self.clone(), self.turn.get());
        let (document, image) = { let s = self.session.borrow(); (s.document().clone(), s.image().clone()) };
        let source = document.source.clone();
        self.say(SUGGEST_READING);
        self.work().set_reading(true);
        ui::spawn(async move {
            // Le hors-cadre aussi ; ce qui est déjà masqué n'est plus lu.
            let lines = ui::job(move || ocr::lines(&render::flatten(&Document { crop: document.whole(), ..Document::clone(&document) }, &image))).await;
            me.work().set_reading(false);
            if turn != me.turn.get() || me.is_gone() || me.closed.get() { return; } // une autre capture est ouverte depuis
            if me.session.borrow().document().source != source { me.suggest(); return; } // tournée, coupée ou reprise pendant la lecture : les masques tomberaient à côté
            let Some(lines) = lines else { me.say(TEXT_FAILED_TEXT); return };
            let found = sensitive::find(&lines);
            me.session.borrow_mut().mask(found.iter().map(|f| f.1));
            me.say(&if found.is_empty() { SUGGEST_NONE.into() } else { format(SUGGEST_DONE, &[&editor::told(&found.iter().map(|f| f.0).collect::<Vec<_>>())]) });
            me.focus();
        });
    }
}
