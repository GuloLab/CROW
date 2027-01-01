//! Choix d'un modèle et des captures à assembler (WRT-26).
use crate::{app::{app, why_unreadable}, history::at_size, ui::{self, Pick, TemplateWindow}, windows::{screens, titlebar}};
use crow_core::{Moment, log, project, recent, render, strings, templates::{self, TemplateKind::{self, *}}};
use slint::{ComponentHandle, Model, VecModel};
use std::{cell::{Cell, RefCell}, path::PathBuf, rc::Rc};

const OFFERED: usize = 30; // les plus récentes ; pour les autres, la recherche
const MAX_QUERY: usize = 200;
const KINDS: [TemplateKind; 5] = [Row, Column, Grid, BeforeAfter, Steps]; // ordre de la fenêtre

struct Template {
    ui: TemplateWindow,
    paths: RefCell<Vec<PathBuf>>, // celles qui sont montrées
    chosen: RefCell<Vec<PathBuf>>,
    rows: Rc<VecModel<Pick>>,
    turn: Cell<u32>,
    making: Cell<bool>, // un assemblage à la fois
}

thread_local!(static OPEN: RefCell<Option<Rc<Template>>> = const { RefCell::new(None) });

/// `owner` : fenêtre de CROW, devant laquelle elle s'ouvre.
pub fn open(owner: isize) {
    if let Some(t) = OPEN.with_borrow(Clone::clone) { ui::raise(t.ui.window()); return; }
    let ui = ui::make(ui::Style::default(), TemplateWindow::new);
    ui::dress(&ui);
    let t = Rc::new(Template { ui, paths: RefCell::default(), chosen: RefCell::default(), rows: Rc::default(), turn: Cell::new(0), making: Cell::new(false) });
    OPEN.set(Some(t.clone()));
    let on = |act: fn(&Rc<Template>)| { let me = Rc::downgrade(&t); move || if let Some(t) = me.upgrade() { act(&t); } };
    t.ui.set_picks(t.rows.clone().into());
    t.ui.on_chosen(on(Template::refresh));
    t.ui.on_create(on(|t| { let t = t.clone(); ui::spawn(async move { t.create().await; }); }));
    t.ui.on_closed(on(|t| t.close()));
    t.ui.on_searched({ let me = Rc::downgrade(&t); move |text| if let Some(t) = me.upgrade() { t.fill(text.chars().take(MAX_QUERY).collect()); } });
    t.ui.on_picked({ let me = Rc::downgrade(&t); move |i| if let Some(t) = me.upgrade() { t.pick(i as usize); } });
    t.ui.window().on_close_requested(|| { OPEN.take(); slint::CloseRequestResponse::HideWindow });
    t.refresh();
    t.fill(String::new());
    if let (Some(r), Some(d)) = (titlebar::place(owner), screens::of(owner)) { ui::center(t.ui.window(), (860.0, 640.0), r, d.scale); }
    ui::open(&t.ui);
    t.ui.invoke_take_keys();
}

fn most(kind: TemplateKind) -> usize { if kind == BeforeAfter { 2 } else { templates::MAX_IMAGES } }
/// Ce qu'il reste à faire, et si l'assemblage est possible.
fn advice(count: usize, most: usize) -> (bool, String) {
    if count > most { (false, strings::format(strings::TEMPLATE_TOO_MANY, &[&most])) } else if count < 2 { (false, strings::TEMPLATE_HINT.into()) } else { (true, strings::format(strings::TEMPLATE_COUNT, &[&count])) }
}

impl Template {
    fn kind(&self) -> TemplateKind { KINDS[self.ui.get_kind() as usize] }
    fn close(&self) { let _ = self.ui.hide(); OPEN.take(); }

    fn fill(self: &Rc<Self>, query: String) {
        let turn = self.turn.get() + 1;
        self.turn.set(turn);
        let (t, library, index, scale) = (self.clone(), app().paths.library.clone(), app().index.clone(), self.ui.window().scale_factor());
        ui::spawn(async move {
            let found: Vec<PathBuf> = ui::job(move || { let all = recent::all(&library, None); index.find(&all, &query).into_iter().take(OFFERED).map(|f| f.path.clone()).collect() }).await;
            if t.turn.get() != turn { return; }
            t.paths.replace(found.clone());
            t.rows.set_vec(found.iter().map(|path| Pick { title: recent::title(path).into(), ..Default::default() }).collect::<Vec<_>>());
            t.refresh();
            for (i, path) in found.into_iter().enumerate() {
                let image = ui::job(move || project::preview(&path).map(|(image, _)| at_size(&image, 160.0, 106.0, scale))).await;
                if t.turn.get() != turn { return; }
                if let (Some((image, w, h)), Some(row)) = (image, t.rows.row_data(i)) { t.rows.set_row_data(i, Pick { picture: ui::picture(&image), picture_width: w, picture_height: h, ..row }); }
            }
        });
    }

    fn pick(self: &Rc<Self>, i: usize) {
        { let (paths, mut chosen) = (self.paths.borrow(), self.chosen.borrow_mut()); let Some(path) = paths.get(i) else { return }; match chosen.iter().position(|c| c == path) { Some(at) => { chosen.remove(at); } None => chosen.push(path.clone()) } }
        self.refresh();
    }

    fn refresh(self: &Rc<Self>) {
        let chosen = self.chosen.borrow();
        for (i, path) in self.paths.borrow().iter().enumerate() {
            let (order, Some(row)) = (chosen.iter().position(|c| c == path).map_or(0, |at| at as i32 + 1), self.rows.row_data(i)) else { continue };
            let next = Pick { order, spoken: if order > 0 { format!("{}, {order}", row.title).into() } else { row.title.clone() }, ..row.clone() };
            if next != row { self.rows.set_row_data(i, next); }
        }
        let (ready, hint) = advice(chosen.len(), most(self.kind()));
        self.ui.set_ready(ready && !self.making.get());
        self.ui.set_hint(hint.into());
    }

    async fn create(self: Rc<Self>) {
        let (paths, kind) = (self.chosen.borrow().clone(), self.kind());
        if !paths.iter().all(|p| app().up_to_date(p)) { self.refresh(); self.ui.set_hint(strings::NOT_UP_TO_DATE.into()); return; }
        self.making.set(true);
        self.refresh();
        // Aplaties : ce qu'un masque cache reste dans la capture d'origine.
        let made = ui::job(move || Ok(templates::compose(&paths.iter().map(|p| project::read(p).map(|c| render::finished(&c.document, &c.image))).collect::<crow_core::Result<Vec<_>>>()?, kind, Moment::now()))).await;
        self.making.set(false);
        match made { Ok(project) => { app().new_project(project); self.close(); } Err(e) => { log::error("Modèle", &e); self.refresh(); self.ui.set_hint(why_unreadable(&e).into()); } }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn before_and_after_takes_two_captures_and_the_others_twelve() {
        assert_eq!([(0, Row), (1, Row), (2, Row), (12, Steps), (13, Grid), (2, BeforeAfter), (3, BeforeAfter)].map(|(n, kind)| advice(n, most(kind)).0), [false, false, true, true, false, true, false]);
    }
}
