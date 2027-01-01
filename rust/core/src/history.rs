//! États successifs du document. Une étape coûte un pointeur par annotation, donc aucune limite (ARCH § 8.2).
use crate::{Document, connectors::relinked};
use std::sync::Arc;

pub struct History { states: Vec<Arc<Document>>, at: usize }

impl History {
    pub fn new(start: Arc<Document>) -> History { History { states: vec![start], at: 0 } }
    pub fn current(&self) -> &Arc<Document> { &self.states[self.at] }
    pub fn can_undo(&self) -> bool { self.at > 0 }
    pub fn can_redo(&self) -> bool { self.at + 1 < self.states.len() }

    /// Nouvel état ; ceux qui avaient été annulés sont perdus. Un geste de l'utilisateur n'en ajoute qu'un, et aucun si rien n'a changé.
    pub fn add(&mut self, document: Document) {
        let document = relinked(document).bounded();
        if same(&document, self.current()) { return; }
        self.states.truncate(self.at + 1);
        self.states.push(Arc::new(document));
        self.at += 1;
    }

    pub fn undo(&mut self) { self.at = self.at.saturating_sub(1); }
    pub fn redo(&mut self) { if self.can_redo() { self.at += 1; } }

    /// Ne garde que l'état actuel.
    pub fn clear(&mut self) { *self = History::new(self.current().clone()); }
}

/// Égalité qui ne lit une annotation que si elle a été refaite : un long tracé partagé ne coûte rien.
pub fn same(a: &Document, b: &Document) -> bool {
    let Document { source, crop, items, captured, finish, tags, guide } = a; // un champ nouveau doit être comparé ici
    std::ptr::eq(a, b) || (source, crop, captured, finish, tags, guide) == (&b.source, &b.crop, &b.captured, &b.finish, &b.tags, &b.guide)
        && items.len() == b.items.len() && items.iter().zip(&b.items).all(|(a, b)| Arc::ptr_eq(a, b) || a == b)
}
