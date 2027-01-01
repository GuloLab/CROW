//! Session de l'éditeur sans fenêtre : gestes, rangement, fichiers.
#[path = "../common/mod.rs"]
mod common;
mod arrange;
mod files;
mod gestures;
mod window;

use common::*;
use crow_core::{geom::pt, session::{Looks, Session, Tool}, *};

fn with(size: i32, tool: Tool, looks: Looks, items: impl Into<Vec<Annotation>>) -> Session {
    let mut s = Session::new(doc(size, size, items), plain(0xFFFF_FFFF, size, size), looks);
    s.set_tool(tool);
    s
}
fn session(tool: Tool, items: impl Into<Vec<Annotation>>) -> Session { with(400, tool, Looks::new(red()), items) }

/// Rayon d'une poignée dans ces essais.
const REACH: f64 = 8.0;
fn drag(s: &mut Session, from: Point, to: Point) { s.press(from, REACH, false); s.move_to(to, false, &[]); s.release(); }
fn click(s: &mut Session, at: Point) { s.press(at, REACH, false); s.release(); }

fn items(s: &Session) -> Vec<Annotation> { s.document().items.iter().map(|a| Annotation::clone(a)).collect() }
fn only(s: &Session) -> Annotation { let [a] = &items(s)[..] else { panic!("{:?}", s.document().items) }; a.clone() }
fn chosen(s: &Session) -> Annotation { Annotation::clone(s.selected().expect("une seule choisie")) }
fn from(a: &Annotation) -> Point { a.span().unwrap().0 }
fn to(a: &Annotation) -> Point { a.span().unwrap().1 }
fn froms(s: &Session) -> Vec<Point> { s.document().items.iter().map(|a| from(a)).collect() }
fn lefts(s: &Session) -> Vec<f64> { froms(s).iter().map(|p| p.x).collect() }
/// La même, d'un point à l'autre.
fn spanning(a: &Annotation, from: Point, to: Point) -> Annotation { let mut a = a.clone(); let (f, t) = a.span_mut().unwrap(); (*f, *t) = (from, to); a }
fn points(a: &Annotation) -> Vec<Point> { let Kind::Stroke { points, .. } = &a.kind else { panic!("{a:?}") }; points.to_vec() }
fn text_of(a: &Annotation) -> &str { let Kind::Text { text, .. } = &a.kind else { panic!("{a:?}") }; text }
fn is_arrow(a: &Annotation) -> bool { matches!(a.kind, Kind::Arrow { .. }) }
fn line(x0: f64, y0: f64, x1: f64, y1: f64) -> Annotation { Annotation::shape(ShapeKind::Line, pt(x0, y0), pt(x1, y1), Style::new(Color::RED, 2.0)) }
