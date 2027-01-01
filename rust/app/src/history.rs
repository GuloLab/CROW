//! Historique des captures et des vidéos : dans la fenêtre de CROW, et en bande sous l'éditeur. Il lit les dossiers et les suit, seulement tant qu'il est visible.
use crate::{app::{app, copy_image, why_unreadable}, guide, tags, ui::{self, Captures, Deed, Entry, Tile, Way}, windows::{clipboard, drag, shell, video_preview, watch::Watch}};
pub use crow_core::gallery::Only;
use crow_core::{Bitmap, Moment, gallery::{self, Row, Step}, log, picture_import, project, recent::{self, SavedCapture}, render, strings};
use slint::{ComponentHandle, Model, VecModel, platform::{PointerEventButton, WindowEvent}};
use std::{cell::{Cell, RefCell}, collections::HashMap, path::{Path, PathBuf}, rc::{Rc, Weak}, time::{Duration, SystemTime}};

/// Mesures de ui/history.slint : vignette, pas d'une vignette à la suivante, hauteur d'une rangée, et ce qu'y ajoute le nom d'un jour.
const DAYS: (f32, f32, f32) = (176.0, 117.0, 190.0);
const STRIP: (f32, f32, f32) = (138.0, 92.0, 152.0);
const ROW: f32 = 154.0;
const DAY: f32 = 25.0;
const BAR: f32 = 17.0; // place de la barre de défilement
const SETTLE: Duration = Duration::from_millis(300); // une écriture provoque plusieurs signaux
const READERS: usize = 4;

struct Item {
    id: i32, // le même tant que le fichier reste dans la liste
    file: SavedCapture,
    video: bool,
    size: String,
    length: String,
    /// Et sa taille à l'écran.
    picture: Option<(slint::Image, f32, f32)>,
    /// Version demandée, et pour quelle échelle.
    asked: Option<(SystemTime, f32)>,
}

type With = Box<dyn Fn(&mut dyn FnMut(Captures, &slint::Window))>;

pub struct History {
    me: Weak<History>,
    with: With,
    days: bool,
    opened: Box<dyn Fn(&Path)>,
    reported: Box<dyn Fn(&str)>,
    changed: Box<dyn Fn()>,
    items: RefCell<Vec<Item>>,
    rows: RefCell<Vec<(Row, f32)>>, // et leur place
    tiles: Rc<VecModel<Tile>>,
    current: RefCell<Option<PathBuf>>,
    query: RefCell<String>,
    only: Cell<Only>,
    shown: Cell<bool>,
    place: Cell<(f32, f32)>,
    at: Cell<i32>, // capture qui a le clavier
    last: Cell<i32>,
    turn: Cell<u32>,
    readers: Cell<usize>,
    settle: slint::Timer,
    watches: RefCell<Vec<(PathBuf, Watch)>>,
}

thread_local!(static ALL: RefCell<Vec<Weak<History>>> = const { RefCell::new(vec![]) });
fn all() -> Vec<Rc<History>> { ALL.with_borrow_mut(|a| { a.retain(|h| h.strong_count() > 0); a.iter().filter_map(Weak::upgrade).collect() }) }
/// Relit les dossiers dans toutes les fenêtres qui montrent l'historique.
pub fn read() { for h in all() { h.reload(); } }
/// L'index connaît une capture de plus : les recherches et les étiquettes changent.
pub fn index_changed() { for h in all() { if h.query.borrow().is_empty() { h.show(); } else { h.soon(); } } }

impl History {
    /// Anime l'historique de cette fenêtre, qui contient un composant `History` (ui/history.slint). `days` : rangé par jour, comme dans la fenêtre de CROW ; sinon, en bande.
    /// `opened` : l'utilisateur ouvre ce fichier. `reported` : ce qu'il faut lui dire. `changed` : le nombre de captures a changé.
    pub fn attach<T: ComponentHandle + 'static>(ui: &T, days: bool, opened: impl Fn(&Path) + 'static, reported: impl Fn(&str) + 'static, changed: impl Fn() + 'static) -> Rc<History> where for<'a> Captures<'a>: slint::Global<'a, T> {
        let weak = ui.as_weak();
        let h = Rc::new_cyclic(|me: &Weak<History>| History {
            me: me.clone(), with: Box::new(move |act| if let Some(ui) = weak.upgrade() { act(ui.global::<Captures>(), ui.window()); }), days, opened: Box::new(opened), reported: Box::new(reported), changed: Box::new(changed),
            items: RefCell::default(), rows: RefCell::default(), tiles: Rc::default(), current: RefCell::default(), query: RefCell::default(), only: Cell::default(), shown: Cell::new(false), place: Cell::default(), at: Cell::new(0), last: Cell::new(0), turn: Cell::new(0),
            readers: Cell::new(0), settle: slint::Timer::default(), watches: RefCell::default(),
        });
        let (c, me) = (ui.global::<Captures>(), h.me.clone());
        c.set_days(days);
        c.set_tiles(h.tiles.clone().into());
        // `changed` de Slint : ce rappel arrive pendant la mise en page.
        c.on_look({ let me = me.clone(); move |w, height| if let Some(h) = me.upgrade() { let wide = h.place.replace((w, height)).0 != w; if wide { h.arrange(); } else { h.show(); } } });
        c.on_act({ let me = me.clone(); move |deed, id| if let Some(h) = me.upgrade() { h.act(deed, id); } });
        c.on_menu({ let me = me.clone(); move |id, x, y| if let Some(h) = me.upgrade() { h.menu(id, x, y); } });
        c.on_step({ let me = me.clone(); move |way| if let Some(h) = me.upgrade() { h.step(way); } });
        c.on_entered(move || if let Some(h) = me.upgrade() { h.enter(); });
        ALL.with_borrow_mut(|a| a.push(h.me.clone()));
        h.set_shown(true);
        h
    }

    fn with<T>(&self, act: impl FnOnce(Captures, &slint::Window) -> T) -> Option<T> { let (mut act, mut out) = (Some(act), None); (self.with)(&mut |c, w| if let Some(act) = act.take() { out = Some(act(c, w)); }); out }
    fn owner(&self) -> isize { self.with(|_, w| ui::handle_of(w)).flatten().unwrap_or(0) }

    // --- Ce qu'il montre ---

    /// Caché, il ne suit plus les dossiers et rend ses vignettes.
    pub fn set_shown(&self, on: bool) {
        if self.shown.replace(on) == on { return; }
        if on {
            if let Err(e) = std::fs::create_dir_all(&app().paths.library) { log::error("Dossier de l'historique", &e); }
            self.reload();
            return;
        }
        self.settle.stop();
        self.watches.take();
        self.turn.set(self.turn.get() + 1);
        self.items.take();
        self.arrange();
    }
    /// Capture ouverte dans la fenêtre : elle est encadrée.
    pub fn set_current(&self, path: Option<&Path>) { self.current.replace(path.map(Path::to_owned)); self.mark(); }
    /// Celle qui prendra la place de cette capture si elle est supprimée.
    pub fn neighbour(&self, path: &Path) -> Option<PathBuf> { let all: Vec<SavedCapture> = self.items.borrow().iter().map(|i| i.file.clone()).collect(); gallery::neighbour(&all, path).map(Path::to_owned) }
    /// Mots cherchés ; vide : tout l'historique (LIB-04).
    pub fn set_query(&self, query: &str) { if self.query.replace(query.into()) != query && self.shown.get() { self.wait(); } }
    pub fn set_only(&self, only: Only) { if self.only.replace(only) != only { self.reload(); } }
    /// Captures, puis vidéos.
    pub fn counts(&self) -> (usize, usize) { let items = self.items.borrow(); let videos = items.iter().filter(|i| i.video).count(); (items.len() - videos, videos) }

    fn mark(&self) {
        let current = { let (c, items) = (self.current.borrow(), self.items.borrow()); items.iter().position(|i| Some(&i.file.path) == c.as_ref()).map(|i| (i, items[i].id)) };
        if let Some((i, id)) = current.filter(|_| !self.days) { self.at.set(id); self.reveal(i); } // le clavier entre dans la bande par elle
        self.show();
    }

    fn wait(&self) { let me = self.me.clone(); self.settle.start(slint::TimerMode::SingleShot, SETTLE, move || if let Some(h) = me.upgrade() { h.reload(); }); }
    fn soon(&self) { if self.shown.get() && !self.settle.running() { self.wait(); } }

    /// Suit un dossier, s'il existe : celui des vidéos n'est créé qu'à la première.
    fn follow(&self, folder: &Path) {
        if self.watches.borrow().iter().any(|w| w.0 == folder) { return; }
        let signal = |name: &str| if name.is_empty() || recent::is_listed(name) { ui::post(|| for h in all() { h.soon(); }); }; // une vidéo en cours est écrite sans cesse
        if let Some(w) = Watch::new(folder, signal) { self.watches.borrow_mut().push((folder.to_owned(), w)); }
    }

    fn reload(&self) {
        self.settle.stop();
        if !self.shown.get() { return; }
        let app = app();
        let (library, videos, index) = (app.paths.library.clone(), app.paths.videos.clone(), app.index.clone());
        self.follow(&library);
        self.follow(&videos);
        let turn = self.turn.get() + 1;
        self.turn.set(turn);
        let (query, only, me) = (self.query.borrow().clone(), self.only.get(), self.me.clone());
        ui::spawn(async move {
            let searched = !query.is_empty();
            let found = ui::job(move || { let all = gallery::saved(only, &library, &videos); index.find(&all, &query).into_iter().cloned().collect::<Vec<_>>() }).await;
            let Some(h) = me.upgrade().filter(|h| h.turn.get() == turn) else { return };
            h.merge(found, searched);
        });
    }

    fn merge(&self, found: Vec<SavedCapture>, searched: bool) {
        let first = {
            let mut items = self.items.borrow_mut();
            let (first, at) = (items.is_empty(), items.iter().position(|i| i.id == self.at.get()));
            let mut before: HashMap<PathBuf, Item> = items.drain(..).map(|i| (i.file.path.clone(), i)).collect();
            items.extend(found.into_iter().map(|file| match before.remove(&file.path) {
                Some(i) => Item { file, ..i }, // modifiée : l'ancienne image reste jusqu'à la nouvelle
                None => { self.last.set(self.last.get() + 1); Item { id: self.last.get(), video: recent::is_video(&file.path), file, size: String::new(), length: String::new(), picture: None, asked: None } }
            }));
            if let Some(i) = items.get(at.unwrap_or(0).min(items.len().saturating_sub(1))) && !items.iter().any(|i| i.id == self.at.get()) { self.at.set(i.id); } // le clavier passe à la voisine
            first
        };
        let empty = if searched { strings::SEARCH_NONE } else if !self.days { "" } else if self.only.get() == Only::Videos { strings::VIDEO_EMPTY } else { strings::HISTORY_EMPTY };
        self.with(|c, _| c.set_empty(empty.into()));
        self.arrange();
        if first { self.mark(); } // ensuite, sans ramener en arrière qui fait défiler
        (self.changed)();
        app().read_captures();
    }

    /// Remet les captures en rangées, selon la largeur et la date du jour.
    pub fn arrange(&self) {
        let content = {
            let (items, columns) = (self.items.borrow(), (((self.place.get().0 - BAR) / DAYS.2) as usize).max(1));
            if self.days {
                let files: Vec<SavedCapture> = items.iter().map(|i| i.file.clone()).collect();
                let mut y = 0.0;
                self.rows.replace(gallery::arrange(&files, columns, Moment::now()).into_iter().map(|r| { let at = y; y += ROW + if r.day.is_some() { DAY } else { 0.0 }; (r, at) }).collect());
                y
            } else { items.len() as f32 * STRIP.2 }
        };
        let count = self.items.borrow().len() as i32;
        self.with(|c, _| { c.set_count(count); c.set_content(content); });
        self.show();
    }

    /// Met à l'écran ce qui y est visible, et une rangée de part et d'autre ; rend les autres vignettes.
    fn show(&self) {
        let Some((top, scale)) = self.with(|c, w| (c.get_top(), w.scale_factor())) else { return };
        let (size, mut wanted, mut seen) = (self.place.get(), vec![], 0..0);
        {
            let (items, current, today) = (self.items.borrow(), self.current.borrow(), Moment::now());
            if self.days {
                let rows = self.rows.borrow();
                let near = |r: &&(Row, f32)| r.1 + ROW + DAY > top - ROW && r.1 < top + size.1 + ROW;
                for (row, y) in rows.iter().filter(near) {
                    let under = if let Some(day) = &row.day { wanted.push(Tile { id: -items[row.first].id, heading: day.as_str().into(), x: 8.0, y: y + 4.0, ..Default::default() }); DAY } else { 0.0 };
                    for i in 0..row.count { wanted.push(tile(&items[row.first + i], current.as_deref(), i as f32 * DAYS.2 + 3.0, y + under + 3.0, None)); }
                    seen = if seen.is_empty() { row.first } else { seen.start }..row.first + row.count;
                }
            } else {
                seen = ((top / STRIP.2) as usize).saturating_sub(1).min(items.len())..(((top + size.0) / STRIP.2) as usize + 2).min(items.len());
                for i in seen.clone() { wanted.push(tile(&items[i], current.as_deref(), i as f32 * STRIP.2 + 3.0, 3.0, Some(today))); }
            }
        }
        for (i, item) in self.items.borrow_mut().iter_mut().enumerate() { if !seen.contains(&i) { (item.picture, item.asked) = (None, None); } }
        let focused = wanted.iter().position(|t| t.heading.is_empty() && t.id == self.at.get()).map_or(-1, |i| i as i32);
        merge(&self.tiles, wanted);
        self.with(|c, _| { c.set_at(self.at.get()); c.set_focused(focused); });
        while self.readers.get() < READERS && self.load(seen.clone(), scale) {}
    }

    /// Lit une vignette hors du fil d'interface, puis la suivante. Faux s'il n'y en a plus à lire.
    fn load(&self, seen: std::ops::Range<usize>, scale: f32) -> bool {
        let next = self.items.borrow_mut().get_mut(seen).into_iter().flatten().find(|i| i.asked != Some((i.file.written, scale))).map(|i| { i.asked = Some((i.file.written, scale)); (i.id, i.file.path.clone(), i.video) });
        let Some((id, path, video)) = next else { return false };
        let (cell, me) = (if self.days { DAYS } else { STRIP }, self.me.clone());
        self.readers.set(self.readers.get() + 1);
        ui::spawn(async move {
            let (picture, size, length) = ui::job(move || {
                let (picture, size, length) = if video { video_preview::read(&path, 400).map_or((None, (0, 0), Duration::ZERO), |v| (v.image, v.size, v.length)) } else { project::preview(&path).map_or((None, (0, 0), Duration::ZERO), |(image, s)| (Some(image), (s.0 as u32, s.1 as u32), Duration::ZERO)) };
                (picture.map(|p| at_size(&p, cell.0, cell.1, scale)), size, length)
            }).await;
            let Some(h) = me.upgrade() else { return };
            h.readers.set(h.readers.get() - 1);
            if let Some(i) = h.items.borrow_mut().iter_mut().find(|i| i.id == id) {
                if size.0 > 0 && (!video || length > Duration::ZERO) { i.size = format!("{} × {}", size.0, size.1); }
                if length > Duration::ZERO { i.length = gallery::clock(length); }
                i.picture = picture.map(|(p, w, h)| (ui::picture(&p), w, h));
            }
            h.show();
        });
        true
    }

    // --- Clavier ---

    fn rank(&self, id: i32) -> Option<usize> { self.items.borrow().iter().position(|i| i.id == id) }

    /// Le clavier arrive : par la capture ouverte, sinon par celle qu'il avait quittée, sinon par la première visible.
    fn enter(&self) {
        let open = self.items.borrow().iter().find(|i| Some(&i.file.path) == self.current.borrow().as_ref()).map(|i| i.id);
        if let Some(id) = open.filter(|_| !self.days) { self.at.set(id); }
        else if !self.tiles.iter().any(|t| t.id == self.at.get()) && let Some(t) = self.tiles.iter().find(|t| t.id > 0) { self.at.set(t.id); }
        if let Some(i) = self.rank(self.at.get()) { self.reveal(i); }
        self.show();
    }

    fn step(&self, way: Way) {
        let Some(from) = self.rank(self.at.get()) else { return };
        let step = match way { Way::Left => Step::Left, Way::Right => Step::Right, Way::Up => Step::Up, Way::Down => Step::Down, Way::PageUp => Step::PageUp, Way::PageDown => Step::PageDown, Way::Home => Step::Home, Way::End => Step::End };
        let last = self.items.borrow().len() - 1;
        let to = if self.days { let rows: Vec<Row> = self.rows.borrow().iter().map(|r| r.0.clone()).collect(); gallery::next(&rows, from, step) } else {
            let page = ((self.place.get().0 / STRIP.2) as usize).max(1);
            match step { Step::Left => from.saturating_sub(1), Step::Right => from + 1, Step::PageUp => from.saturating_sub(page), Step::PageDown => from + page, Step::Home => 0, Step::End => last, Step::Up | Step::Down => from }.min(last)
        };
        self.at.set(self.items.borrow()[to].id);
        self.reveal(to);
        self.show();
    }

    /// Fait défiler jusqu'à cette capture.
    fn reveal(&self, i: usize) {
        let (start, length, room) = if self.days {
            let rows = self.rows.borrow();
            let Some((r, y)) = rows.iter().find(|r| (r.0.first..r.0.first + r.0.count).contains(&i)) else { return };
            (*y, ROW + if r.day.is_some() { DAY } else { 0.0 }, self.place.get().1)
        } else { (i as f32 * STRIP.2, STRIP.2, self.place.get().0) };
        if room <= 0.0 { return; }
        self.with(|c, _| { let top = c.get_top(); if start < top { c.set_top(start); } else if start + length > top + room { c.set_top((start + length - room).max(0.0)); } });
    }

    // --- Actions ---

    fn act(&self, deed: Deed, id: i32) {
        let Some((path, video)) = self.rank(id).map(|i| { let i = &self.items.borrow()[i]; (i.file.path.clone(), i.video) }) else { return };
        let Some(me) = self.me.upgrade() else { return };
        match deed {
            Deed::Open => if video { app().open_project(&path, None); } else { (self.opened)(&path); },
            Deed::Reveal => shell::reveal(&path),
            Deed::Copy => ui::spawn(async move { me.copy(&path, video).await; }),
            Deed::Remove => ui::spawn(async move { me.remove(&path, video).await; }),
            Deed::Drag => ui::spawn(async move { me.drag(&path, video).await; }),
        }
    }

    fn menu(&self, id: i32, x: f32, y: f32) {
        let Some((path, video)) = self.rank(id).map(|i| { let i = &self.items.borrow()[i]; (i.file.path.clone(), i.video) }) else { return };
        let Some((origin, scale)) = self.with(|_, w| (ui::origin(w), ui::scale(w) as f32)) else { return };
        let deed = |deed| { let me = self.me.clone(); move || if let Some(h) = me.upgrade() { h.act(deed, id); } };
        let mut all = vec![Entry::new(strings::HISTORY_OPEN, deed(Deed::Open)).hint(strings::KEY_ENTER), Entry::new(strings::EDITOR_COPY, deed(Deed::Copy)).hint("Ctrl+C"), Entry::new(strings::TRAY_OPEN_FOLDER, deed(Deed::Reveal))];
        let guided = app().index.get(&path).is_some_and(|e| e.guide.is_some());
        let task = |act: fn(Rc<History>, PathBuf)| { let (me, path) = (self.me.clone(), path.clone()); move || if let Some(h) = me.upgrade() { act(h, path.clone()); } };
        if !video { all.push(Entry::new(strings::TAGS_MENU, task(|h, path| ui::spawn(async move { if let Err(e) = tags::edit(h.owner(), &path).await { log::error("Étiquettes", &e); (h.reported)(why_unreadable(&e)); } })))); }
        if guided { all.push(Entry::new(strings::GUIDE_OPEN, task(|h, path| ui::spawn(async move { match app().document(&path).await { Ok(d) => if let Some(step) = d.guide { guide::open(step.id); }, Err(e) => { log::error("Guide", &e); (h.reported)(why_unreadable(&e)); } } })))); }
        all.extend([Entry::line(), Entry::new(strings::EDITOR_DELETE, deed(Deed::Remove)).hint(strings::KEY_DELETE)]);
        ui::menu(all, (origin.x + (x * scale) as i32, origin.y + (y * scale) as i32));
    }

    /// L'image finale et la date d'une capture. Ce qui ne va pas est dit.
    async fn flat(&self, path: &Path) -> Option<(Bitmap, Moment)> {
        if !app().up_to_date(path) { (self.reported)(strings::NOT_UP_TO_DATE); return None; }
        let from = path.to_owned();
        let read = ui::job(move || project::read(&from).map(|p| (render::finished(&p.document, &p.image), p.document.captured))).await;
        read.inspect_err(|e| { log::error("Lecture depuis l'historique", e); (self.reported)(why_unreadable(e)); }).ok()
    }

    async fn copy(&self, path: &Path, video: bool) {
        if video { (self.reported)(if clipboard::file(path) { strings::VIDEO_COPIED } else { strings::CLIPBOARD_BUSY_TEXT }); return; }
        if let Some((image, _)) = self.flat(path).await { (self.reported)(if copy_image(image).await { strings::EDITOR_COPIED } else { strings::CLIPBOARD_BUSY_TEXT }); }
    }

    async fn remove(&self, path: &Path, video: bool) {
        let question = strings::format(if video { strings::VIDEO_DELETE_CONFIRM } else { strings::HISTORY_DELETE_CONFIRM }, &[&recent::title(path)]);
        if !ui::ask(self.owner(), strings::EDITOR_DELETE, &question, false).await { return; }
        let gone = app().recycle(path);
        (self.reported)(match (video, gone) { (true, true) => strings::VIDEO_DELETED, (true, false) => strings::VIDEO_DELETE_FAILED, (false, true) => strings::HISTORY_DELETED, (false, false) => strings::HISTORY_DELETE_FAILED });
        self.reload();
    }

    async fn drag(&self, path: &Path, video: bool) {
        if video { drag::file(self.owner(), path); } else if let Some((image, taken)) = self.flat(path).await { app().drag(self.owner(), image, taken).await; }
        // Windows a gardé la souris : Slint n'a pas su que le bouton est relâché.
        self.with(|_, w| for event in [WindowEvent::PointerReleased { position: slint::LogicalPosition::new(-1.0, -1.0), button: PointerEventButton::Left }, WindowEvent::PointerExited] { w.dispatch_event(event); });
    }
}

/// `today` : dans la bande, où l'heure suffit pour aujourd'hui.
fn tile(i: &Item, current: Option<&Path>, x: f32, y: f32, today: Option<Moment>) -> Tile {
    let (title, open) = (recent::title(&i.file.path), current == Some(&i.file.path));
    let tags = app().index.get(&i.file.path).filter(|e| !e.tags.is_empty()).map(|e| format!("\n{}", e.tags.join(", "))).unwrap_or_default();
    let spoken = if i.video { format!("{}, {title}{}{}", strings::MODE_VIDEO, if i.length.is_empty() { "" } else { ", " }, i.length) } else if open { strings::format(strings::HISTORY_CURRENT, &[&title]) } else { title.clone() };
    let (picture, width, height) = i.picture.clone().unwrap_or_default();
    Tile {
        id: i.id, heading: "".into(), x, y, label: today.map_or_else(|| gallery::time(&i.file.path), |t| gallery::label(&i.file, t)).into(), size: i.size.as_str().into(), length: i.length.as_str().into(), spoken: spoken.into(), tip: (title + &tags).into(),
        picture, picture_width: width, picture_height: height, video: i.video, current: open,
    }
}

/// Ne change que ce qui diffère : une vignette survolée, ou qu'un lecteur d'écran lit, reste la même.
fn merge(model: &VecModel<Tile>, wanted: Vec<Tile>) {
    let same = |a: &Tile, b: &Tile| a.id == b.id;
    let count = wanted.len();
    for (i, tile) in wanted.into_iter().enumerate() {
        while model.row_data(i).is_some_and(|t| !same(&t, &tile)) && (i..model.row_count()).any(|j| model.row_data(j).is_some_and(|t| same(&t, &tile))) { model.remove(i); }
        match model.row_data(i) { Some(t) if t == tile => {} Some(t) if same(&t, &tile) => model.set_row_data(i, tile), _ => model.insert(i, tile) }
    }
    while model.row_count() > count { model.remove(count); }
}

/// Réduite aux pixels de sa place, jamais agrandie. Et sa taille en unités d'affichage.
pub fn at_size(image: &Bitmap, width: f32, height: f32, scale: f32) -> (Bitmap, f32, f32) {
    let (w, h) = (image.width() as f32, image.height() as f32);
    let fit = (width / w).min(height / h).min(1.0);
    (picture_import::fitted(image, (w.max(h) * fit * scale).round().max(1.0) as i32), w * fit, h * fit)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_what_changes_is_replaced_in_the_view() {
        let t = |id: i32, label: &str| Tile { id, label: label.into(), ..Default::default() };
        let model = VecModel::from(vec![t(1, "a"), t(2, "b"), t(3, "c"), t(4, "d")]);
        let check = |wanted: Vec<Tile>| { merge(&model, wanted.clone()); assert_eq!(model.iter().collect::<Vec<_>>(), wanted); };
        check(vec![t(9, "nouvelle"), t(1, "a"), t(3, "changée"), t(4, "d")]);
        check(vec![t(4, "d"), t(5, "e")]);
        check(vec![t(5, "e"), t(4, "d")]);
        check(vec![]);
    }

    #[test]
    fn a_thumbnail_is_reduced_to_its_pixels_and_never_enlarged() {
        let big = at_size(&crow_core::templates::blank(400, 200), 176.0, 117.0, 1.5);
        assert_eq!((big.0.width(), big.0.height(), big.1, big.2), (264, 132, 176.0, 88.0));
        let small = at_size(&crow_core::templates::blank(50, 40), 176.0, 117.0, 1.5);
        assert_eq!((small.0.width(), small.0.height(), small.1, small.2), (50, 40, 50.0, 40.0));
    }
}
