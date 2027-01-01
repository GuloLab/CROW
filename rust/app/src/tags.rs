//! Étiquettes d'une capture (LIB-04).
use crate::{app::app, ui::{self, Tag, TagsWindow}, windows::foreground};
use crow_core::{Document, Result, document::utf16_cut};
use slint::{ComponentHandle, Model, VecModel};
use std::{cell::Cell, path::Path, rc::Rc};

/// Coche une étiquette, ou ajoute celle qui manque.
fn add(tags: &VecModel<Tag>, name: &str, on: bool) {
    let same = tags.iter().position(|t| t.name.to_lowercase() == name.to_lowercase());
    match same { Some(i) => if on { let t = tags.row_data(i).unwrap_or_default(); tags.set_row_data(i, Tag { on, ..t }); }, None => tags.push(Tag { name: name.into(), on }) }
}
/// Plusieurs à la fois, séparées par des virgules.
fn take(tags: &VecModel<Tag>, written: &str) { for name in written.split(',').map(str::trim).filter(|t| !t.is_empty()) { add(tags, utf16_cut(name, Document::MAX_TAG), true); } }

/// Demande les étiquettes de cette capture, et les enregistre. `owner` : fenêtre bloquée d'ici là.
pub async fn edit(owner: isize, path: &Path) -> Result<()> {
    let now = app().document(path).await?.tags.unwrap_or_default();
    let tags = Rc::new(VecModel::default());
    for t in &now { add(&tags, t, true); }
    for t in app().index.tags().iter().take(30) { add(&tags, t, false); }
    let ui = ui::make(ui::Style::default(), TagsWindow::new);
    ui::dress(&ui);
    ui.set_tags(tags.clone().into());
    let (reply, wait) = ui::answer();
    let reply = Rc::new(Cell::new(Some(reply)));
    let close = move |save: bool| if let Some(r) = reply.take() { r.send(save); };
    ui.on_toggled({ let tags = tags.clone(); move |i, on| if let Some(t) = tags.row_data(i as usize) { tags.set_row_data(i as usize, Tag { on, ..t }); } });
    ui.on_take({ let tags = tags.clone(); move |written| take(&tags, &written) });
    ui.on_saved({ let (tags, close) = (tags.clone(), close.clone()); move |written| { take(&tags, &written); close(true); } });
    ui.on_closed({ let close = close.clone(); move || close(false) });
    ui.window().on_close_requested(move || { close(false); slint::CloseRequestResponse::KeepWindowShown });
    ui::open(&ui);
    ui.invoke_take_keys();
    if let Some(h) = ui::handle(&ui).await { foreground::own(h, owner); }
    let save = wait.await == Some(true);
    foreground::free(owner);
    let _ = ui.hide();
    if !save { return Ok(()); }
    let chosen: Vec<String> = tags.iter().filter(|t| t.on).map(|t| t.name.into()).collect();
    app().note(path, move |d| d.tagged(chosen)).await
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_written_tag_checks_the_one_already_known() {
        let tags = VecModel::default();
        add(&tags, "Facture", false);
        take(&tags, " facture ,, projet X,");
        assert_eq!(tags.iter().map(|t| (t.name.to_string(), t.on)).collect::<Vec<_>>(), [("Facture".to_string(), true), ("projet X".to_string(), true)]);
    }
}
