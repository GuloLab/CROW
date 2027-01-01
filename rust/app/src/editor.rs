//! Éditeur d'image. Les gestes sont dans `crow_core::session`, le dessin de la surface dans `crow_core::editor` ; ici, la fenêtre.
//!
//! Une méthode qui change la session finit par `refresh`. La surface n'est dessinée que dans `frame`, une fois par image de l'écran, quel que soit le nombre de messages de la souris.
mod files;
mod look;

use crate::{app::{self, app}, film, history::History, ui::{self, Act, EditorWindow, Work}, windows::{foreground, pointer, screens}};
use crow_core::{Annotation, Bitmap, Document, Guid, Kind, Point, Rect, Result, Vector, autosave::AutoSave, color_code, editing::hit, editor::{self, HANDLE_REACH, Scene, View, box_of, name_of}, geom::{pt, round, vec2}, log, project::Project, render, selection::{CaptureRequest, CaptureUse}, session::{Edge, Looks, Session, Tool}, strings::{self, format}, Style};
use look::Lists;
use slint::{CloseRequestResponse, ComponentHandle, Image, Rgba8Pixel, SharedPixelBuffer, SharedString, TimerMode, language::{PointerEventButton, PointerEventKind}, platform::Key, winit_030::{EventResult, WinitWindowAccessor, winit::event::WindowEvent}};
use std::{cell::{Cell, RefCell}, path::{Path, PathBuf}, rc::Rc, sync::Arc, time::{Duration, Instant}};

/// Déplacement d'un cran de molette ou d'une flèche, en unités d'affichage.
const STEP: f64 = 48.0;

pub struct Editor {
    ui: EditorWindow,
    history: RefCell<Option<Rc<History>>>,
    path: RefCell<PathBuf>,
    /// Dernière image glissée d'ici vers une autre application : elle ne s'ajoute pas à elle-même.
    given: RefCell<PathBuf>,
    session: RefCell<Session>,
    /// Vide une fois la capture lâchée.
    save: RefCell<Option<AutoSave>>,
    saving: slint::Timer,
    view: RefCell<View>,
    lists: RefCell<Lists>,
    /// Document dont parle le message du bas.
    reported: RefCell<Option<Arc<Document>>>,
    /// Tant que ses masques ne changent pas, l'index peut garder son texte ; vide : il l'a oublié.
    indexed: RefCell<Option<Arc<Document>>>,
    /// Dernière capture demandée dans l'historique.
    wanted: RefCell<Option<PathBuf>>,
    /// Change avec la capture montrée : un travail commencé pour une autre est abandonné.
    turn: Cell<u32>,
    /// La capture suivante s'ouvre dans la fenêtre la plus récente.
    used: Cell<Instant>,
    gone: Cell<bool>,
    closed: Cell<bool>,
    /// Le prochain clic prend une couleur ; l'outil et l'annotation choisis ne changent pas.
    picking: Cell<bool>,
    pressed: Cell<bool>,
    /// Bouton du milieu : l'image suit la souris.
    grabbed: Cell<Option<Point>>,
    clicked: Cell<Option<(Instant, Point)>>,
    /// Texte montré par la zone de saisie.
    noted: Cell<Option<Guid>>,
    /// La session a changé pendant un geste : à montrer à la prochaine image de l'écran.
    late: Cell<bool>,
    stale: Cell<bool>,
    drawn: Cell<((u32, u32), crow_core::Color)>,
    /// Images de la surface : celle que Slint montre, et celle où dessiner la suivante.
    buffers: RefCell<[SharedPixelBuffer<Rgba8Pixel>; 2]>,
}

thread_local!(static ALL: RefCell<Vec<Rc<Editor>>> = const { RefCell::new(vec![]) });

/// Appelle une méthode de l'éditeur s'il existe encore.
macro_rules! on { ($me:expr, |$e:ident $(, $a:ident)*| $do:expr) => {{ let me = $me.clone(); move |$($a),*| me.upgrade().map(|$e| $do).unwrap_or_default() }}; }

pub fn open(project: Project, path: &Path) {
    let ui = ui::make(ui::Style::default(), EditorWindow::new);
    ui::dress(&ui);
    let document = Arc::new(project.document.clone());
    let (session, save) = begin(project, path, Tool::Arrow);
    let editor = Rc::new(Editor {
        ui, history: RefCell::default(), path: RefCell::new(path.into()), given: RefCell::default(), session: RefCell::new(session), save: RefCell::new(Some(save)), saving: slint::Timer::default(), view: RefCell::default(), lists: RefCell::default(),
        reported: RefCell::default(), indexed: RefCell::new(Some(document)), wanted: RefCell::default(), turn: Cell::new(0), used: Cell::new(Instant::now()), gone: Cell::new(false), closed: Cell::new(false), picking: Cell::new(false),
        pressed: Cell::new(false), grabbed: Cell::new(None), clicked: Cell::new(None), noted: Cell::new(None), late: Cell::new(false), stale: Cell::new(true), drawn: Cell::default(), buffers: RefCell::new([SharedPixelBuffer::new(0, 0), SharedPixelBuffer::new(0, 0)]),
    });
    editor.wire();
    editor.prepare_look();
    editor.follow_film();
    editor.size_to_image();
    ALL.with_borrow_mut(|a| a.push(editor.clone()));
    editor.refresh();
    ui::open(&editor.ui);
    editor.ui.invoke_focus_canvas();
}

/// Réglages de la dernière fois, et sauvegarde automatique.
fn begin(project: Project, path: &Path, tool: Tool) -> (Session, AutoSave) {
    let s = app().settings.borrow().clone();
    let usable = |s: &Style| Style { thickness: s.thickness.clamp(1.0, 100.0), ..s.clone() };
    let looks = Looks { highlighter: usable(&s.highlighter), mask: s.mask, bubble: s.bubble, fill: s.fill, text: crow_core::settings::TextLook { size: s.text_look.size.clamp(8.0, 1000.0), ..s.text_look }, effect: crow_core::settings::EffectLook { strength: s.effect_look.strength.clamp(2.0, 200.0), ..s.effect_look }, ..Looks::new(usable(&s.style)) };
    let document = Arc::new(project.document);
    let mut session = Session::new(document.clone(), project.image.clone(), looks);
    session.set_tool(tool);
    session.set_stamp(s.stamp);
    let save = AutoSave::new(path.into(), document, project.image, path.exists().then_some(project.png)); // une capture neuve s'écrit tout de suite
    (session, save)
}

/// Éditeur où cette capture est ouverte.
pub fn of(path: &Path) -> Option<Rc<Editor>> { let name = |p: &Path| PathBuf::from(p.to_string_lossy().to_lowercase()); all().into_iter().find(|e| !e.is_gone() && name(&e.path()) == name(path)) }
/// Dernier éditeur actif. Une fenêtre qui attend la réponse à une question ne change pas de capture.
pub fn last() -> Option<Rc<Editor>> { all().into_iter().filter(|e| !e.is_gone() && foreground::is_enabled(e.handle())).max_by_key(|e| e.used.get()) }
pub fn with_handle(handle: isize) -> Option<Rc<Editor>> { all().into_iter().find(|e| handle != 0 && e.handle() == handle) }
pub fn all() -> Vec<Rc<Editor>> { ALL.with_borrow(|a| a.clone()) }

// --- Vie de la fenêtre

impl Editor {
    pub fn path(&self) -> PathBuf { self.path.borrow().clone() }
    pub fn handle(&self) -> isize { ui::handle_of(self.ui.window()).unwrap_or(0) }
    /// Sa capture vient d'être supprimée : plus rien à sauvegarder.
    pub fn is_gone(&self) -> bool { self.gone.get() }
    pub fn document(&self) -> Document { Document::clone(&self.session.borrow().latest()) }
    /// Change ce qui accompagne l'image : étiquettes, place dans un guide.
    pub fn note(&self, change: impl FnOnce(Document) -> Document) { self.session.borrow_mut().note(|d| change(d.clone())); self.refresh(); }
    pub fn raise(&self) { ui::raise(self.ui.window()); }
    /// Le même bouton arrête la vidéo en cours.
    pub fn follow_film(&self) { self.work().set_filming(film::is_filming()); }

    /// Montre ce projet à la place du sien ; le rend s'il ne peut pas, la capture actuelle n'étant pas enregistrée.
    pub fn try_replace(self: &Rc<Self>, project: Project, path: &Path) -> Option<Project> {
        if !self.stored() { return Some(project); }
        self.swap(project, path);
        None
    }
    /// Sans effet si l'utilisateur a changé d'avis pendant la lecture.
    pub fn replace(self: &Rc<Self>, project: Project, path: &Path) {
        if self.wanted.borrow().as_deref() != Some(path) { return; }
        let Some(project) = self.try_replace(project, path) else { return };
        let (me, path) = (self.clone(), path.to_owned());
        ui::spawn(async move { if me.may_lose().await && me.wanted.borrow().as_deref() == Some(&path) { me.swap(project, &path); } });
    }
    fn swap(self: &Rc<Self>, project: Project, path: &Path) {
        self.wanted.replace(Some(path.into())); // une lecture en cours ne la remplacera pas
        self.let_go();
        if let Some(s) = self.save.take() { s.release(); }
        let tool = match self.session.borrow().tool() { Tool::Crop => Tool::Arrow, tool => tool };
        self.indexed.replace(Some(Arc::new(project.document.clone())));
        let (session, save) = begin(project, path, tool);
        self.session.replace(session);
        self.save.replace(Some(save));
        self.path.replace(path.into());
        self.gone.set(false);
        self.turn.set(self.turn.get() + 1);
        if let Some(h) = &*self.history.borrow() { h.set_current(Some(path)); }
        self.view.borrow_mut().fit();
        self.refresh();
        self.focus();
        app().read_captures();
        render::forget(); // l'image précédente peut peser 50 Mo
    }

    /// Nouvelle image sous les mêmes annotations (CAP-21).
    pub fn renew(self: &Rc<Self>, image: Bitmap, pointer: Option<Annotation>) {
        self.let_go();
        self.session.borrow_mut().commit();
        let old = self.session.borrow().document().clone();
        let size = (image.width(), image.height());
        let same = size == old.source.uncut() || size == (old.source.width, old.source.height);
        if self.restart(old.on(size.0, size.1, pointer), image) { self.say(if same { strings::RENEW_DONE } else { strings::RENEW_MOVED }); } else { self.say(strings::PURGE_FAILED); }
        self.focus();
    }
    /// Repart de ce document et de cette image, une fois écrits. Faux s'ils ne peuvent pas l'être : rien n'a changé.
    fn restart(&self, document: Document, image: Bitmap) -> bool {
        let document = Arc::new(document);
        if !self.save.borrow_mut().as_mut().is_some_and(|s| s.replace(document.clone(), image.clone()).is_ok()) { return false; }
        self.session.borrow_mut().restart(Document::clone(&document), image);
        self.view.borrow_mut().fit();
        self.forget_text();
        true
    }

    /// Enregistre tout de suite ; faux si c'est impossible : ses derniers masques manquent peut-être au fichier.
    pub fn rescue(&self) -> bool {
        // Appelée aussi après une erreur imprévue, peut-être au milieu d'une de ces méthodes.
        let (Ok(session), Ok(mut save)) = (self.session.try_borrow(), self.save.try_borrow_mut()) else { return false };
        save.as_mut().is_none_or(|s| s.save_now(session.latest()).is_ok())
    }
    /// Termine ce qui est en cours et l'enregistre, avant de quitter la capture.
    fn stored(&self) -> bool {
        if self.is_gone() { return true; }
        self.let_go();
        self.session.borrow_mut().commit();
        self.rescue()
    }
    async fn may_lose(&self) -> bool { ui::ask(self.handle(), strings::EDITOR_TITLE, strings::CLOSE_UNSAVED, false).await }

    /// Son fichier est à la Corbeille : passe à sa voisine de l'historique, ou se ferme.
    pub fn vanish(self: &Rc<Self>) {
        self.gone.set(true);
        if let Some(s) = self.save.take() { s.release(); }
        let next = self.history.borrow().as_ref().and_then(|h| h.neighbour(&self.path()));
        match next.filter(|n| of(n).is_none()) { Some(next) => self.show(&next), None => self.close() }
    }
    /// Capture choisie dans l'historique.
    fn show(self: &Rc<Self>, path: &Path) {
        self.wanted.replace(Some(path.into()));
        if path == self.path() && !self.is_gone() { self.focus(); } else { app().open_project(path, Some(self.clone())); }
    }

    /// Ferme, sauf si l'utilisateur garde une capture qui n'a pas pu être enregistrée.
    pub async fn try_close(&self) -> bool {
        if !self.closed.get() { if !self.stored() && !self.may_lose().await { return false; } self.close(); }
        true
    }
    /// Lâche tout : le fichier, l'image et ce que le rendu en gardait.
    pub fn close(&self) {
        if self.closed.replace(true) { return; }
        self.wanted.take();
        self.saving.stop();
        if let Some(s) = self.save.take() { s.release(); }
        let _ = self.ui.hide();
        let mine = ALL.with_borrow_mut(|a| a.iter().position(|e| std::ptr::eq(&**e, self)).map(|i| a.swap_remove(i)));
        app().read_captures(); // ce qui vient d'être masqué sort de l'index
        ui::later(move || { drop(mine); render::forget(); }); // pas pendant un événement de cette fenêtre
    }

    /// Image à 100 % si l'écran de la souris le permet, au milieu de celui-ci.
    fn size_to_image(&self) {
        let Some(d) = screens::under_pointer() else { return };
        let (image, history) = (self.session.borrow().document().source.clone(), app().settings.borrow().show_history);
        let (w, h) = (d.bounds.width as f64, d.bounds.height as f64);
        let width = (image.width as f64 + 48.0 * d.scale).max(1600.0 * d.scale).min(w * 0.9);
        let height = (image.height as f64 + if history { 460.0 } else { 280.0 } * d.scale).max(560.0 * d.scale).min(h * 0.85);
        let (frame, title) = (16.0 * d.scale, 39.0 * d.scale); // bordures et titre compris, comme WPF
        let place = screens::work_area(&d).unwrap_or(d.bounds);
        self.ui.window().set_size(slint::PhysicalSize::new((width - frame) as u32, (height - title) as u32));
        self.ui.window().set_position(slint::PhysicalPosition::new(place.x + ((place.width as f64 - width) / 2.0) as i32, place.y + ((place.height as f64 - height) / 2.0) as i32));
    }

    fn work(&self) -> Work<'_> { self.ui.global::<Work>() }

    fn wire(self: &Rc<Self>) {
        let (me, w) = (Rc::downgrade(self), self.work());
        w.on_fold(|widths, room| {
            const ORDER: [i32; 6] = [1, 6, 3, 5, 4, 2];
            let groups: Vec<_> = slint::Model::iter(&widths).map(f64::from).zip(ORDER).collect();
            look::rows(editor::fold(&groups, room as f64))
        });
        w.on_do(on!(me, |e, act| e.act(act)));
        w.on_picked_tool(on!(me, |e, i| e.run(|e| e.session.borrow_mut().set_tool(editor::TOOLS[i as usize]))));
        w.on_set(on!(me, |e, part, i| e.set(part, i as usize)));
        w.on_picked_swatch(on!(me, |e, i| e.pick_swatch(i as usize)));
        w.on_picked_border(on!(me, |e, i| e.pick_border(i as usize)));
        w.on_picked_theme(on!(me, |e, i| e.run(|e| e.apply_theme(i as usize))));
        w.on_removed_theme(on!(me, |e, i| e.remove_theme(i as usize)));
        w.on_faded(on!(me, |e, percent| e.fade(percent as f64)));
        w.on_fade_done(on!(me, |e| e.keep_opacity()));
        w.on_zoomed(on!(me, |e, v| e.zoom(if v.abs() < 0.1 { 1.0 } else { (v as f64).exp2() }))); // 100 % s'attrape facilement
        w.on_coded(on!(me, |e, code| e.type_code(&code)));
        w.on_spectrum_at(on!(me, |e, x, y| e.show_code(&color_code::of(color_code::at(x as f64, y as f64)))));
        w.on_spectrum_done(on!(me, |e| e.type_code(&e.work().get_code())));
        w.on_width_typed(on!(me, |e, text| e.type_width(&text)));
        w.on_frame_shadow_set(on!(me, |e, on| e.finish(|f| f.shadow = on)));
        w.on_layer(on!(me, |e, i, add, span| e.choose(i as usize, add, span)));
        w.on_layer_hide(on!(me, |e, i| e.flip_layer(i as usize, true)));
        w.on_layer_lock(on!(me, |e, i| e.flip_layer(i as usize, false)));
        w.on_retarget(on!(me, |e| { e.refresh(); e.back_to_work(); }));
        w.on_work(on!(me, |e| e.back_to_work()));
        w.on_pointer(on!(me, |e, kind, button, x, y, shift, control| e.pointer(kind, button, e.physical(x, y), shift, control)));
        w.on_gone(on!(me, |e| { e.work().set_pointer_text("".into()); if e.picking.get() { e.refresh(); } })); // la couleur montrée n'est pas encore prise
        w.on_wheel(on!(me, |e, dx, dy, x, y, shift, control| e.wheel(vec2(dx as f64, dy as f64) / 60.0, e.physical(x, y), shift, control))); // Slint compte 60 par cran
        w.on_canvas_key(on!(me, |e, text, control, shift, alt, again| e.canvas_key(&text, control && !alt, shift, alt && !control, again)));
        w.on_canvas_key_up(on!(me, |e, text| if direction(&text).is_some() && e.session.borrow().tool() != Tool::Crop { e.session.borrow_mut().commit(); e.refresh(); }));
        w.on_window_key(on!(me, |e, text, control, shift, alt| e.window_key(&text, control, shift, alt)));
        w.on_note_key(on!(me, |e, text, control, shift, alt| e.note_key(&text, control, shift, alt)));
        w.on_typed(on!(me, |e, text| e.typed(&text)));
        w.on_give(on!(me, |e| e.give()));
        w.set_history_shown(app().settings.borrow().show_history);
        w.set_layers_shown(app().settings.borrow().show_layers);

        let history = History::attach(&self.ui, false, { let me = me.clone(); move |path: &Path| if let Some(e) = me.upgrade() { e.show(path); } }, { let me = me.clone(); move |text: &str| if let Some(e) = me.upgrade() { e.say(text); } }, || ());
        history.set_current(Some(&self.path()));
        self.history.replace(Some(history));

        let window = self.ui.window();
        window.on_close_requested(on!(me, |e| { ui::spawn(async move { e.try_close().await; }); CloseRequestResponse::KeepWindowShown }));
        window.on_winit_window_event(move |_, event| {
            let Some(e) = me.upgrade() else { return EventResult::Propagate };
            match event {
                WindowEvent::RedrawRequested => e.frame(),
                WindowEvent::Focused(true) => e.used.set(Instant::now()),
                WindowEvent::Focused(false) => e.let_go(), // une autre fenêtre prend la souris
                WindowEvent::DroppedFile(path) => e.dropped(path),
                _ => {}
            }
            EventResult::Propagate
        });
    }
}

// --- Ce que montre la fenêtre

impl Editor {
    fn scale(&self) -> f64 { self.ui.window().scale_factor() as f64 }
    /// Point de la surface, en pixels de l'écran.
    fn physical(&self, x: f32, y: f32) -> Point { let s = self.scale(); pt(x as f64 * s, y as f64 * s) }
    /// Longueur affichée, en pixels de l'image.
    fn image_length(&self, shown: f64) -> f64 { shown * self.scale() / self.view.borrow().zoom() }
    fn reach(&self) -> f64 { self.image_length(HANDLE_REACH) }
    fn surface_size(&self) -> (u32, u32) { let (s, side) = (self.ui.window().scale_factor(), |v: f32, s: f32| (v * s).round().max(0.0) as u32); (side(self.ui.get_view_width(), s), side(self.ui.get_view_height(), s)) }
    /// Centre de ce qui est visible, en pixels de l'image.
    fn middle(&self) -> Point { let v = self.view.borrow(); v.to_image(v.middle()) }

    fn redraw(&self) { self.stale.set(true); self.ui.window().request_redraw(); }

    /// Remet la fenêtre d'accord avec la session.
    fn refresh(&self) {
        let w = self.work();
        {
            let s = self.session.borrow();
            let d = s.document();
            self.view.borrow_mut().show(&s.shown(), self.surface_size());
            let size = s.frame().map_or_else(|| d.size(), |f| (f.width, f.height));
            w.set_size_text(format(strings::SELECTOR_SIZE, &[&size.0, &size.1]).into());
            let chosen = s.selection();
            let bounds = chosen.iter().filter_map(|a| box_of(a)).fold(Rect::EMPTY, |all, b| all.union(b));
            w.set_selection_text(if bounds.is_empty() { "".into() } else { format(strings::SELECTOR_SIZE, &[&round(bounds.width), &round(bounds.height)]).into() });
            if !self.reported.borrow().as_ref().is_some_and(|r| Arc::ptr_eq(r, d)) || s.frame().is_some_and(|f| f != d.crop) { w.set_message("".into()); }
            w.set_can_purge(editor::can_purge(d));
            w.set_can_undo(s.can_undo());
            w.set_can_redo(s.can_redo());
            w.set_chosen(!chosen.is_empty());
            w.set_can_group(s.can_group());
            w.set_is_group(s.is_group());
            w.set_can_connect(s.can_connect());
            w.set_can_spread(s.can_spread());
        }
        self.show_look();
        self.show_finish();
        self.show_layers();
        self.show_note();
        self.keep();
        self.follow_masks();
        self.redraw();
    }

    /// Juste avant que Slint ne dessine la fenêtre.
    fn frame(&self) {
        if self.late.replace(false) { self.refresh(); }
        let (size, back) = (self.surface_size(), ui::palette().background);
        if !self.stale.replace(false) && self.drawn.get() == (size, back) || size.0 == 0 || size.1 == 0 { return; }
        self.drawn.set((size, back));
        {
            let (s, mut view, mut buffers) = (self.session.borrow(), self.view.borrow_mut(), self.buffers.borrow_mut());
            let shown = s.shown();
            view.show(&shown, size);
            buffers.swap(0, 1);
            let to = &mut buffers[0];
            if (to.width(), to.height()) != size { *to = SharedPixelBuffer::new(size.0, size.1); }
            Scene::of(&s, &shown, &view, self.scale(), back).paint(to.make_mut_bytes());
            self.work().set_picture(Image::from_rgba8_premultiplied(to.clone()));
        }
        self.show_view();
    }
    /// Zoom, et place de la zone de saisie : ce qui suit la surface.
    fn show_view(&self) {
        let (zoom, w) = (self.view.borrow().zoom(), self.work());
        w.set_zoom_text(format!("{} %", round(zoom * 100.0)).into());
        w.set_zoom(zoom.log2() as f32);
        self.place_note();
    }

    /// `text` parle du document actuel : le message s'en va dès qu'il change.
    fn say(&self, text: &str) { let about = self.session.borrow().document().clone(); self.say_about(about, text); }
    fn say_about(&self, about: Arc<Document>, text: &str) { self.reported.replace(Some(about)); self.work().set_message(text.into()); self.refresh(); }

    /// Suit la sauvegarde automatique tant qu'elle a quelque chose à écrire.
    fn keep(&self) {
        let (s, mut save) = (self.session.borrow(), self.save.borrow_mut());
        let Some(save) = &mut *save else { return };
        save.changed(Instant::now(), || s.latest());
        if !save.pending() || self.saving.running() { return; }
        let me = ALL.with_borrow(|a| a.iter().find(|e| std::ptr::eq(&***e, self)).map(Rc::downgrade)).unwrap_or_default();
        self.saving.start(TimerMode::Repeated, Duration::from_millis(250), move || if let Some(e) = me.upgrade() { e.tick(); });
    }
    fn tick(&self) {
        let report = {
            let (s, mut save) = (self.session.borrow(), self.save.borrow_mut());
            let report = save.as_mut().and_then(|save| save.tick(Instant::now(), || s.latest()));
            if !save.as_ref().is_some_and(AutoSave::pending) { self.saving.stop(); }
            report
        };
        if let Some(Err(_)) = report { self.say(strings::AUTO_SAVE_FAILED); }
    }

    /// Ce que l'index sait du texte de l'image ne vaut plus dès qu'un masque change, sans attendre l'enregistrement ni la fermeture.
    fn follow_masks(&self) {
        let changed = { let s = self.session.borrow(); self.indexed.borrow().as_ref().is_some_and(|old| !Arc::ptr_eq(old, s.document()) && editor::hides_otherwise(old, s.document())) };
        if changed { self.forget_text(); }
    }
    fn forget_text(&self) { self.indexed.take(); app().index.forget(&self.path()); app().read_captures(); } // efface aussi le cache du disque

    fn focus(&self) { if self.session.borrow().typing().is_some() { self.ui.invoke_focus_note(); } else { self.ui.invoke_focus_canvas(); } }
    /// Sauf dans un groupe déplié par-dessus l'image : d'autres réglages suivent peut-être.
    fn back_to_work(&self) { if self.work().get_group() < 0 { self.focus(); } }

    /// Une commande : ferme les menus, et rend le clavier à l'image.
    fn run(&self, act: impl FnOnce(&Self)) {
        let w = self.work();
        w.set_menu(Act::None);
        w.set_group(-1);
        if self.picking.get() { self.pick(false); }
        act(self);
        self.refresh();
        self.focus();
    }

    fn act(self: &Rc<Self>, act: Act) {
        let edit = |change: fn(&mut Session)| self.run(|e| change(&mut e.session.borrow_mut()));
        let w = self.work();
        match act {
            Act::None => {}
            Act::Capture => app().capture(self.handle(), CaptureRequest::default(), 0),
            Act::Film => if film::is_filming() { app().record(); } else { app().capture(self.handle(), CaptureRequest { usage: CaptureUse::Video, ..Default::default() }, 0); },
            Act::Settings => app().show_settings(false),
            Act::AllHistory => app().show_main(true),
            Act::Undo => edit(Session::undo),
            Act::Redo => edit(Session::redo),
            Act::Front => edit(|s| s.reorder(true)),
            Act::Back => edit(|s| s.reorder(false)),
            Act::Group => edit(Session::toggle_group),
            Act::Connect => edit(Session::connect),
            Act::Duplicate => edit(Session::duplicate),
            Act::Delete => edit(Session::delete),
            Act::EdgeLeft => edit(|s| s.align(Edge::Left)),
            Act::EdgeCenter => edit(|s| s.align(Edge::Center)),
            Act::EdgeRight => edit(|s| s.align(Edge::Right)),
            Act::EdgeTop => edit(|s| s.align(Edge::Top)),
            Act::EdgeMiddle => edit(|s| s.align(Edge::Middle)),
            Act::EdgeBottom => edit(|s| s.align(Edge::Bottom)),
            Act::SpreadAcross => edit(|s| s.spread(true)),
            Act::SpreadDown => edit(|s| s.spread(false)),
            Act::CropApply => edit(|s| s.set_tool(Tool::Select)), // quitter l'outil valide le cadre
            Act::CropReset => edit(Session::reset_frame),
            Act::Turn => self.run(Self::turn_image),
            Act::Flip => edit(|s| s.turn_image(true)),
            Act::Finish | Act::Align => w.set_menu(act),
            Act::Themes => { self.fill_themes(); w.set_menu(act); }
            Act::FreeColor => self.open_free_color(),
            Act::KeepTheme => self.keep_theme(),
            Act::Bold | Act::Italic | Act::Left | Act::Center | Act::Right | Act::Shadow => { self.toggle(act); self.back_to_work(); }
            Act::Pick => { let on = !self.picking.get(); w.set_group(-1); self.pick(on); self.focus(); }
            Act::Layers => self.run(|e| { let on = !e.work().get_layers_shown(); app().change(|s| s.show_layers = on); e.work().set_layers_shown(on); }),
            Act::History => self.run(Self::toggle_history),
            Act::Fit => self.run(|e| e.view.borrow_mut().fit()),
            Act::Actual => self.run(|e| e.zoom(1.0)),
            Act::ZoomIn => self.run(|e| e.zoom_by(1.25)),
            Act::ZoomOut => self.run(|e| e.zoom_by(0.8)),
            Act::Pin => { let me = self.clone(); self.run(|_| me.pin()); }
            Act::Copy => { let me = self.clone(); self.run(|_| me.copy()); }
            Act::Save => { let me = self.clone(); self.run(|_| me.export()); }
            Act::Paste => { let me = self.clone(); self.run(|_| me.paste()); }
            Act::Picture => { let me = self.clone(); self.run(|_| me.choose_pictures()); }
            Act::Purge => self.ask_purge(),
            Act::Renew => self.ask_renew(),
            Act::Suggest => self.suggest(),
        }
    }

    fn toggle_history(&self) { let on = !self.work().get_history_shown(); app().change(|s| s.show_history = on); self.work().set_history_shown(on); self.back_to_work(); }
    fn turn_image(&self) { self.session.borrow_mut().turn_image(false); self.view.borrow_mut().fit(); }
    /// Le milieu de la surface ne bouge pas.
    fn zoom(&self, zoom: f64) { let at = self.view.borrow().middle(); self.zoom_at(zoom, at); }
    fn zoom_by(&self, by: f64) { let zoom = self.view.borrow().zoom(); self.zoom(zoom * by); }
    fn zoom_at(&self, zoom: f64, at: Point) { self.view.borrow_mut().set_zoom(zoom, at); self.show_view(); self.redraw(); }
    fn pan(&self, by: Vector) { self.view.borrow_mut().pan(by); self.place_note(); self.redraw(); }
}

// --- Souris

impl Editor {
    fn pointer(&self, kind: PointerEventKind, button: PointerEventButton, at: Point, shift: bool, control: bool) {
        match (kind, button) {
            (PointerEventKind::Down, PointerEventButton::Left) => self.press(at, shift, control),
            (PointerEventKind::Up, PointerEventButton::Left) => self.let_go(),
            (PointerEventKind::Down, PointerEventButton::Middle) => self.grabbed.set(Some(at)),
            (PointerEventKind::Up, PointerEventButton::Middle) => self.grabbed.set(None),
            (PointerEventKind::Cancel, _) => { self.grabbed.set(None); self.let_go(); }
            (PointerEventKind::Move, _) => self.moved(at, shift, control),
            _ => {}
        }
    }

    fn press(&self, at: Point, shift: bool, control: bool) {
        let (image, reach) = (self.view.borrow().to_image(at), self.reach());
        if self.picking.get() { self.take_color(image); return; }
        let twice = self.clicked.take().is_some_and(|(when, old)| when.elapsed() < pointer::double_click() && (at - old).length() <= 4.0 * self.scale());
        if !twice { self.clicked.set(Some((Instant::now(), at))); }
        {
            let mut s = self.session.borrow_mut();
            let note = (twice && s.tool() != Tool::Crop).then(|| hit(s.document(), image, reach).filter(|a| a.is_text()).cloned()).flatten();
            if s.typing().is_some() { s.commit(); } // cliquer ailleurs termine la saisie, rien de plus
            else if let Some(note) = note { s.start_typing(note); }
            else if s.tool() == Tool::Fill { s.fill_at(image, reach); }
            else {
                s.magnetic = !control; // Ctrl suspend l'aimantation et les liens
                s.press(image, reach, shift || control);
                pointer::passed(); // ce qui précède l'appui ne fait pas partie du geste
                self.pressed.set(true);
            }
        }
        self.refresh();
        self.focus();
    }

    /// Fin du geste, même si une autre fenêtre prend la souris.
    fn let_go(&self) {
        if !self.pressed.replace(false) { return; }
        self.session.borrow_mut().release();
        self.refresh();
    }

    fn moved(&self, at: Point, shift: bool, control: bool) {
        if let Some(from) = self.grabbed.get() { self.grabbed.set(Some(at)); self.pan(at - from); }
        let image = self.view.borrow().to_image(at);
        let passed: Vec<Point> = { let v = self.view.borrow(); pointer::passed().into_iter().map(|(x, y)| v.to_image(at + vec2(x as f64, y as f64))).collect() };
        if self.pressed.get() {
            let mut s = self.session.borrow_mut();
            let before = s.revision();
            s.magnetic = !control;
            s.move_to(image, shift, &passed);
            if s.revision() != before { self.late.set(true); self.ui.window().request_redraw(); }
        } else { self.show_cursor(image); }
        let corner = self.session.borrow().shown().crop;
        self.work().set_pointer_text(format(strings::POINTER_AT, &[&(image.x - corner.x as f64).floor(), &(image.y - corner.y as f64).floor()]).into());
        if self.picking.get() { self.preview(image); }
    }

    fn show_cursor(&self, at: Point) {
        const ARROW: i32 = 0; const HAND: i32 = 1; const MOVE: i32 = 2; const TEXT: i32 = 3; const CROSS: i32 = 4;
        let (s, reach) = (self.session.borrow(), self.reach());
        self.work().set_cursor(if self.picking.get() || matches!(s.tool(), Tool::Eraser | Tool::Fill) { CROSS }
            else if s.on_knob(at, reach) || s.handle_at(at, reach).is_some() { HAND }
            else if s.frame_moves(at) || s.selection().iter().any(|a| render::touches(a, at, reach)) { MOVE }
            else if s.tool() == Tool::Text { TEXT }
            else if s.tool() != Tool::Select { CROSS }
            else if hit(s.document(), at, reach).is_some() { MOVE } else { ARROW });
    }

    /// Défilement, horizontal avec Maj, zoom sous le pointeur avec Ctrl. Fraction de cran sur un pavé tactile.
    fn wheel(&self, notches: Vector, at: Point, shift: bool, control: bool) {
        let step = STEP * self.scale();
        if control { let zoom = self.view.borrow().zoom(); self.zoom_at(zoom * 1.25f64.powf(notches.y), at); }
        else if shift && notches.x == 0.0 { self.pan(vec2(notches.y * step, 0.0)); }
        else { self.pan(notches * step); }
    }
}

// --- Clavier

fn is(text: &str, key: Key) -> bool { text == SharedString::from(key).as_str() }
fn direction(text: &str) -> Option<Vector> { [(Key::LeftArrow, -1.0, 0.0), (Key::RightArrow, 1.0, 0.0), (Key::UpArrow, 0.0, -1.0), (Key::DownArrow, 0.0, 1.0)].into_iter().find(|k| is(text, k.0)).map(|k| vec2(k.1, k.2)) }

impl Editor {
    /// Sur l'image seulement : ailleurs, les flèches passent d'un bouton à l'autre.
    fn canvas_key(&self, text: &str, control: bool, shift: bool, alt: bool, again: bool) -> bool {
        let (enter, page) = (is(text, Key::Return), if is(text, Key::PageDown) { 1 } else if is(text, Key::PageUp) { -1 } else { 0 });
        let (tool, note, free) = { let s = self.session.borrow(); (s.tool(), s.selected().filter(|a| a.is_text()).cloned(), s.selection().is_empty() && s.frame().is_none()) };
        let edit = |change: &dyn Fn(&mut Session)| change(&mut self.session.borrow_mut());
        if enter && tool == Tool::Crop { edit(&|s| s.set_tool(Tool::Select)); }
        else if (enter || is(text, Key::F2)) && let Some(note) = note { edit(&|s| s.start_typing(note.clone())); }
        else if enter { if !again { let (at, length) = (self.middle(), self.image_length(160.0)); edit(&|s| s.place(at, length)); } }
        else if page != 0 && control { edit(&|s| s.reorder(page < 0)); }
        else if page != 0 { edit(&|s| s.select_next(page)); self.reveal(); }
        else if let Some(step) = direction(text) {
            let by = step * if shift { 10.0 } else { 1.0 };
            if alt { if step.x == 0.0 || shift { return false; } edit(&|s| s.turn(15.0 * step.x)); }
            else if free { if !control { self.pan(step * (-STEP * self.scale())); } return true; } // rien à déplacer : l'image elle-même
            else if control { edit(&|s| s.grow(by)); }
            else { edit(&|s| s.nudge(by)); }
        }
        else { return false; }
        self.refresh();
        true
    }

    /// Avant la saisie d'un texte, qu'Échap terminerait. Gras et italique ne quittent pas le texte.
    fn common_key(&self, text: &str, control: bool, alt: bool) -> bool {
        if self.picking.get() && is(text, Key::Escape) { self.pick(false); return true; }
        let act = match text.to_lowercase().as_str() { "b" => Act::Bold, "i" => Act::Italic, _ => return false };
        if !control || alt || !self.work().get_has_text() { return false; }
        self.toggle(act);
        true
    }

    /// Les lettres et les raccourcis vont au texte.
    fn note_key(&self, text: &str, control: bool, _shift: bool, alt: bool) -> bool {
        if self.common_key(text, control, alt) { return true; }
        if !is(text, Key::Escape) && !(is(text, Key::Return) && control && !alt) { return false; }
        self.run(|e| e.session.borrow_mut().commit());
        true
    }

    /// Raccourcis de la fenêtre, pour ce que rien n'a pris avant.
    fn window_key(self: &Rc<Self>, text: &str, control: bool, shift: bool, alt: bool) -> bool {
        if self.common_key(text, control, alt) { return true; }
        let key = text.to_lowercase();
        let edit = |change: fn(&mut Session)| change(&mut self.session.borrow_mut());
        match (control, shift, alt, key.as_str()) { // « à », « & » et « - » : touches 0, 1 et 6 d'un clavier français
            (true, true, false, "z") | (true, false, false, "y") => edit(Session::redo),
            (true, false, false, "z") => edit(Session::undo),
            (true, false, false, "d") => edit(Session::duplicate),
            (true, false, false, "a") => edit(Session::select_all),
            (true, false, false, "g") => edit(Session::toggle_group),
            (true, false, false, "l") => edit(Session::connect),
            (true, false, false, "r") => self.turn_image(),
            (true, false, false, "v") => self.paste(),
            (true, false, false, "c") => self.copy(),
            (true, false, false, "s") => self.export(),
            (true, false, false, "e") => self.pin(),
            (true, false, false, "h") => self.toggle_history(),
            (true, _, false, "0" | "à") => self.view.borrow_mut().fit(),
            (true, _, false, "1" | "&") => self.zoom(1.0),
            (true, _, false, "+" | "=") => self.zoom_by(1.25),
            (true, _, false, "-") => self.zoom_by(0.8),
            (false, false, false, "i") if self.work().get_can_pick() => { self.pick(!self.picking.get()); }
            (false, false, false, k) if is(k, Key::Delete) => edit(Session::delete),
            (false, false, false, k) if is(k, Key::Escape) => { self.pressed.set(false); edit(Session::cancel); }
            (false, false, false, k) => {
                let mut letters = k.chars();
                let (Some(letter), None) = (letters.next(), letters.next()) else { return false };
                let Some(tool) = editor::tool_for(letter) else { return false };
                if self.picking.get() { self.pick(false); }
                self.session.borrow_mut().set_tool(tool);
                self.back_to_work(); // le réglage qui avait le clavier a pu disparaître
            }
            _ => return false,
        }
        self.refresh();
        true
    }

    /// Annonce l'annotation choisie au clavier, et l'amène à l'écran si le zoom la laisse dehors.
    fn reveal(&self) {
        let (told, bounds) = {
            let s = self.session.borrow();
            let d = s.document();
            match &s.selection()[..] {
                [] => return,
                [item] => (format(strings::EDITOR_SELECTED, &[&name_of(d, item), &(d.index_of(item.id).unwrap_or(0) + 1), &d.items.len()]), box_of(item)),
                several => (format(strings::SELECTION_COUNT, &[&several.len()]), None),
            }
        };
        self.say(&told);
        let Some(bounds) = bounds else { return };
        let (at, size, middle) = { let v = self.view.borrow(); (v.from_image(bounds.center()), v.size(), v.middle()) };
        if !Rect::new(0.0, 0.0, size.x, size.y).contains(at) { self.pan(middle - at); }
    }
}

// --- Saisie d'un texte

impl Editor {
    /// Ouvre la zone de saisie quand un texte commence, la ferme quand il finit.
    fn show_note(&self) {
        let (now, text) = match self.session.borrow().typing() { Some(a) => (Some(a.id), if let Kind::Text { text, .. } = &a.kind { text.clone() } else { String::new() }), None => (None, String::new()) };
        self.place_note();
        if self.noted.replace(now) == now { return; }
        self.work().set_typing(now.is_some());
        if now.is_none() { return; }
        self.ui.set_note(text.into());
        self.ui.invoke_focus_note();
        self.ui.invoke_end_note();
    }

    /// Place la zone de saisie exactement là où le texte sera dessiné.
    fn place_note(&self) {
        let (s, v, w) = (self.session.borrow(), self.view.borrow(), self.work());
        let Some(a) = s.typing() else { return };
        let Kind::Text { at, font, size, bold, italic, align, balloon, .. } = &a.kind else { return };
        let (corner, scale) = (v.from_image(*at), self.scale());
        let shown = v.zoom() / scale;
        w.set_note_x((corner.x / scale) as f32);
        w.set_note_y((corner.y / scale) as f32);
        w.set_note_size((size * shown) as f32);
        w.set_note_padding((render::padding(*size, balloon.is_some()) * shown) as f32);
        w.set_note_font(font.as_str().into());
        w.set_note_bold(*bold);
        w.set_note_italic(*italic);
        w.set_note_align(*align as i32);
        w.set_note_ink(ui::slint_color(render::ink_of(&a.style)));
        w.set_note_drawn(balloon.is_some());
        w.set_note_back(ui::slint_color(a.style.fill.filter(|_| balloon.is_none()).unwrap_or(crow_core::Color::TRANSPARENT)));
    }

    fn typed(&self, text: &str) {
        if self.noted.get().is_none() { return; }
        self.session.borrow_mut().set_text(text);
        self.keep();
        self.redraw(); // une bulle suit la frappe
    }
}
