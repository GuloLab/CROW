//! Fenêtre d'un guide (CAP-20). Le titre et les textes sont enregistrés dans les captures elles-mêmes.
use crate::{app::{app, name_of, note_file, why_unreadable}, editor, history::at_size, ui::{self, GuideWindow, Reply, Stage}, windows::{screens, shell}};
use crow_core::{Document, Guid, GuideStep, document::utf16_cut, guides, log, project, render, strings};
use slint::{ComponentHandle, Model, VecModel, winit_030::{EventResult, WinitWindowAccessor, winit::event::WindowEvent}};
use std::{cell::{Cell, RefCell}, path::{Path, PathBuf}, rc::Rc, time::SystemTime};

const PICTURE: (f32, f32) = (300.0, 190.0);

struct Entry {
    path: PathBuf,
    saved: GuideStep, // telle qu'elle est dans le fichier
    text: String,
    seen: Option<SystemTime>,
    picture: (slint::Image, f32, f32),
}

struct Guide {
    id: Guid,
    ui: GuideWindow,
    title: RefCell<String>,
    entries: RefCell<Vec<Entry>>,
    rows: Rc<VecModel<Stage>>,
    writing: Cell<bool>,
    waiting: RefCell<Vec<Reply<()>>>,
}

thread_local!(static OPEN: RefCell<Vec<Rc<Guide>>> = const { RefCell::new(vec![]) });
fn all() -> Vec<Rc<Guide>> { OPEN.with_borrow(Clone::clone) }
fn of(id: Guid) -> Option<Rc<Guide>> { all().into_iter().find(|g| g.id == id) }

pub fn open(id: Guid) {
    ui::spawn(async move {
        if let Some(g) = of(id) { g.close().await; } // elle enregistre, et laisse place à sa version à jour
        let folder = app().paths.library.clone();
        let steps = ui::job(move || guides::find(&folder, id)).await;
        if !steps.is_empty() && of(id).is_none() { Guide::show(id, steps); }
    });
}
/// Enregistre les textes en cours de frappe.
pub async fn keep_all() { for g in all() { g.keep().await; } }
/// Comme `keep_all`, sur-le-champ : Windows se ferme, ou CROW s'arrête sur une erreur.
pub fn rescue_all() {
    for (path, step) in all().iter().flat_map(|g| g.changed()) {
        let change = |d| Document { guide: Some(step), ..d };
        if let Some(e) = editor::of(&path) { e.note(change); } else if let Err(e) = note_file(&path, change) { log::error("Étape non enregistrée", &e); }
    }
}

/// Nom de fichier proposé pour ce guide.
fn file_named(title: &str) -> String {
    let name: String = title.chars().map(|c| if c < ' ' || r#""<>|:*?\/"#.contains(c) { '-' } else { c }).collect();
    let name = name.trim_matches([' ', '.']);
    if name.is_empty() { strings::GUIDE } else { name }.into()
}

impl Guide {
    fn show(id: Guid, steps: Vec<(PathBuf, GuideStep)>) {
        let ui = ui::make(ui::Style::default(), GuideWindow::new);
        ui::dress(&ui);
        let rows = Rc::new(VecModel::default());
        ui.set_stages(rows.clone().into());
        ui.set_heading(steps[0].1.title.as_str().into());
        let g = Rc::new(Guide {
            id, ui, rows, title: RefCell::new(steps[0].1.title.clone()), writing: Cell::new(false), waiting: RefCell::default(),
            entries: RefCell::new(steps.into_iter().map(|(path, saved)| Entry { path, text: saved.text.clone(), saved, seen: None, picture: Default::default() }).collect()),
        });
        OPEN.with_borrow_mut(|o| o.push(g.clone()));
        g.listen();
        g.name();
        g.fill(None);
        g.look();
        if let Some(d) = screens::under_pointer() { ui::center(g.ui.window(), (900.0, 760.0), screens::work_area(&d).unwrap_or(d.bounds), d.scale); }
        ui::open(&g.ui);
        g.ui.invoke_take_keys();
    }

    /// Les boutons tiennent la fenêtre faiblement : fermée, elle est détruite et rend sa mémoire.
    fn on<A, R: Default>(self: &Rc<Self>, act: impl Fn(Rc<Guide>, A) -> R + 'static) -> impl Fn(A) -> R + 'static { let me = Rc::downgrade(self); move |a| me.upgrade().map(|g| act(g, a)).unwrap_or_default() }

    fn listen(self: &Rc<Self>) {
        let ui = &self.ui;
        ui.on_titled(self.on(|g, text: slint::SharedString| { let kept = utf16_cut(&text, GuideStep::MAX_TITLE); g.title.replace(kept.into()); g.name(); kept.into() }));
        let written = self.on(|g, (i, text): (i32, slint::SharedString)| {
            let kept = utf16_cut(&text, GuideStep::MAX_TEXT);
            if let Some(e) = g.entries.borrow_mut().get_mut(i as usize) { e.text = kept.into(); g.rows.set_row_data(i as usize, stage(i as usize, e)); }
            slint::SharedString::from(kept)
        });
        ui.on_written(move |i, text| written((i, text)));
        ui.on_opened(self.on(|g, i| { let path = g.entries.borrow().get(i as usize).map(|e| e.path.clone()); if let Some(path) = path { app().open_project(&path, None); } }));
        let moved = self.on(|g, (i, by): (i32, i32)| g.shift(i as usize, (i + by) as usize));
        ui.on_moved(move |i, by| moved((i, by)));
        ui.on_removed(self.on(|g, i| ui::spawn(async move { g.remove(i as usize).await; })));
        let act = |act: fn(Rc<Guide>)| { let run = self.on(move |g, ()| act(g)); move || run(()) };
        ui.on_kept(act(|g| g.keep_soon()));
        ui.on_html(act(|g| ui::spawn(async move { g.export(true).await; })));
        ui.on_markdown(act(|g| ui::spawn(async move { g.export(false).await; })));
        ui.on_add(act(|g| ui::spawn(async move {
            g.keep().await;
            let last = GuideStep { id: g.id, title: g.named(), number: g.entries.borrow().len() as i32, text: String::new() };
            app().record_steps(ui::handle_of(g.ui.window()).unwrap_or(0), Some(last));
        })));
        let close = act(|g| ui::spawn(async move { g.close().await; }));
        ui.window().on_close_requested(move || { close(); slint::CloseRequestResponse::KeepWindowShown }); // le temps d'enregistrer les derniers mots
        let heard = self.on(|g, on: bool| if on { g.look(); } else { g.keep_soon(); });
        ui.window().on_winit_window_event(move |_, event| { if let WindowEvent::Focused(on) = event { heard(*on); } EventResult::Propagate });
    }

    fn say(&self, text: &str) { self.ui.set_message(text.into()); }
    fn named(&self) -> String { let t = self.title.borrow(); if t.trim().is_empty() { strings::GUIDE.into() } else { t.trim().into() } }
    fn name(&self) { self.ui.set_heading_shown(format!("{} — {}", self.named(), strings::APP_NAME).into()); }

    /// `followed` : étape que le clavier suit. Les lignes restent et changent de contenu : Slint ne donne pas le clavier à une ligne qui vient d'être créée.
    fn fill(self: &Rc<Self>, followed: Option<usize>) {
        let entries = self.entries.borrow();
        self.ui.set_full(entries.len() >= GuideStep::MAX_STEPS as usize);
        for (i, e) in entries.iter().enumerate() { if i < self.rows.row_count() { self.rows.set_row_data(i, stage(i, e)); } else { self.rows.push(stage(i, e)); } }
        while self.rows.row_count() > entries.len() { self.rows.remove(self.rows.row_count() - 1); }
        self.ui.set_followed(-1);
        let g = self.clone();
        if let Some(i) = followed { ui::later(move || g.ui.set_followed(i as i32)); }
    }

    fn shift(self: Rc<Self>, from: usize, to: usize) {
        { let mut entries = self.entries.borrow_mut(); if from.max(to) >= entries.len() { return; } entries.swap(from, to); }
        self.fill(Some(to));
        self.keep_soon();
    }

    async fn remove(self: Rc<Self>, i: usize) {
        let (path, left) = { let mut entries = self.entries.borrow_mut(); if i >= entries.len() { return; } (entries.remove(i).path, entries.len()) };
        self.fill(left.checked_sub(1).map(|last| i.min(last)));
        self.take_turn().await;
        let done = self.change(&path, None).await;
        self.end_turn();
        if done { self.say(strings::GUIDE_REMOVED); }
        self.keep().await;
    }

    // --- Enregistrement ---

    /// Une écriture après l'autre.
    async fn take_turn(&self) { while self.writing.replace(true) { let (reply, wait) = ui::answer(); self.waiting.borrow_mut().push(reply); wait.await; } }
    fn end_turn(&self) { self.writing.set(false); for w in self.waiting.take() { w.send(()); } }

    fn keep_soon(self: &Rc<Self>) { let g = self.clone(); ui::spawn(async move { g.keep().await; }); }
    /// Enregistre dans les captures ce qui a changé.
    async fn keep(&self) {
        self.take_turn().await;
        for (path, step) in self.changed() {
            if self.change(&path, Some(step.clone())).await && let Some(e) = self.entries.borrow_mut().iter_mut().find(|e| e.path == path) { e.saved = step; }
        }
        self.end_turn();
    }
    /// Étapes qui diffèrent de leur fichier.
    fn changed(&self) -> Vec<(PathBuf, GuideStep)> {
        let title = self.named();
        self.entries.borrow().iter().enumerate().map(|(i, e)| (e, GuideStep { id: self.id, title: title.clone(), number: i as i32 + 1, text: e.text.clone() })).filter(|(e, step)| e.saved != *step).map(|(e, step)| (e.path.clone(), step)).collect()
    }
    async fn change(&self, path: &Path, guide: Option<GuideStep>) -> bool {
        app().note(path, move |d| Document { guide, ..d }).await.inspect_err(|e| { log::error("Étape non enregistrée", e); self.say(why_unreadable(e)); }).is_ok()
    }

    async fn close(&self) {
        self.keep().await;
        let _ = self.ui.hide();
        OPEN.with_borrow_mut(|o| o.retain(|g| !std::ptr::eq(&**g, self)));
    }

    // --- Images ---

    /// Retire les captures supprimées ailleurs, et relit les images modifiées.
    fn look(self: &Rc<Self>) {
        let gone = { let mut entries = self.entries.borrow_mut(); let before = entries.len(); entries.retain(|e| e.path.exists()); entries.len() < before };
        if gone { self.fill(None); self.keep_soon(); }
        let (g, scale) = (self.clone(), self.ui.window().scale_factor());
        ui::spawn(async move {
            let paths: Vec<PathBuf> = g.entries.borrow().iter().map(|e| e.path.clone()).collect();
            for path in paths {
                let written = std::fs::metadata(&path).and_then(|m| m.modified()).ok();
                { let mut entries = g.entries.borrow_mut(); let Some(e) = entries.iter_mut().find(|e| e.path == path && e.seen != written) else { continue }; e.seen = written; }
                let from = path.clone();
                let Some((image, w, h)) = ui::job(move || project::preview(&from).map(|(image, _)| at_size(&image, PICTURE.0, PICTURE.1, scale))).await else { continue };
                let mut entries = g.entries.borrow_mut();
                let Some(i) = entries.iter().position(|e| e.path == path) else { continue };
                entries[i].picture = (ui::picture(&image), w, h);
                g.rows.set_row_data(i, stage(i, &entries[i]));
            }
        });
    }

    async fn export(&self, html: bool) {
        let (filter, extension) = if html { (strings::GUIDE_HTML_FILTER, "html") } else { (strings::GUIDE_MARKDOWN_FILTER, "md") };
        let owner = ui::handle_of(self.ui.window()).unwrap_or(0);
        let name = format!("{}.{extension}", file_named(&self.named()));
        let Some((file, _)) = ui::job(move || { shell::start(); shell::pick_save(owner, &name, &[(filter.into(), format!("*.{extension}"))], 0) }).await else { return };
        self.keep().await;
        self.say(strings::GUIDE_EXPORTING);
        let all: Vec<(PathBuf, String)> = self.entries.borrow().iter().map(|e| (e.path.clone(), e.text.clone())).collect();
        if !all.iter().all(|(path, _)| app().up_to_date(path)) { self.say(strings::NOT_UP_TO_DATE); return; }
        let (title, to) = (self.named(), file.clone());
        let done = ui::job(move || {
            let steps = all.into_iter().map(|(path, text)| project::read(&path).map(|p| (text, render::finished(&p.document, &p.image)))).collect::<crow_core::Result<Vec<_>>>()?;
            if html { guides::write_html(&to, &title, &steps) } else { guides::write_markdown(&to, &title, &steps) }
        }).await;
        match done { Ok(()) => self.say(&strings::format(strings::GUIDE_EXPORTED, &[&name_of(&file)])), Err(e) => { log::error("Guide non exporté", &e); self.say(strings::GUIDE_EXPORT_FAILED); } }
    }
}

fn stage(i: usize, e: &Entry) -> Stage {
    let (picture, width, height) = e.picture.clone();
    Stage { name: strings::format(strings::GUIDE_STEP_NAME, &[&(i + 1)]).into(), text: e.text.replace("\r\n", "\n").into(), picture, picture_width: width, picture_height: height }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_guide_title_always_makes_a_file_name() {
        assert_eq!(file_named("Ouvrir un compte : étape 1/2 ?"), "Ouvrir un compte - étape 1-2 -");
        assert_eq!(file_named(" Fin... "), "Fin");
        assert_eq!(file_named(".."), strings::GUIDE);
    }

    #[test]
    fn a_text_is_cut_to_what_the_format_allows_without_splitting_a_letter() {
        assert_eq!(utf16_cut("aé😀b", 4), "aé😀");
        assert_eq!(utf16_cut("aé😀b", 3), "aé");
        assert_eq!(utf16_cut("aé", 4), "aé");
    }
}
