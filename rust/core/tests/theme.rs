//! Thèmes et modèles. Les essais du C# qui les couvrent passent par l'éditeur.
mod common;
use common::*;
use crow_core::{geom::pt, templates::{self, TemplateKind}, theme, *};

#[test]
fn a_theme_keeps_opacities_and_what_has_its_own_meaning() {
    let night = theme::built_in()[4].clone();
    let shape = night.on(&Annotation::shape(ShapeKind::Rectangle, pt(0.0, 0.0), pt(5.0, 5.0), Style::filled(Color::argb(128, 1, 2, 3), 9.0, Color::argb(64, 1, 2, 3))));
    assert_eq!(shape.style, Style { shadow: true, ..Style::filled(night.line.with_alpha(128), 4.0, night.fill.with_alpha(64)) });
    let mask = Annotation::redaction(pt(0.0, 0.0), pt(5.0, 5.0), red());
    assert_eq!(night.on(&mask), mask);
    let marker = night.on(&Annotation::stroke(true, &[pt(0.0, 0.0)], red()));
    assert_eq!((marker.style.color, marker.style.thickness), (night.accent, 4.0));
    assert_eq!(night.on_shapes(&red()).fill, None);
}

#[test]
fn templates_arrange_without_ever_enlarging() {
    let sizes = [(400.0, 200.0), (300.0, 300.0), (100.0, 100.0)];
    let (canvas, places) = templates::arrange(&sizes, TemplateKind::Row);
    assert_eq!((canvas, places[0]), ((560.0, 180.0), Rect::new(40.0, 40.0, 200.0, 100.0)));
    assert_eq!(templates::arrange(&sizes, TemplateKind::Column).0, (180.0, 410.0));
    let (canvas, places) = templates::arrange(&sizes, TemplateKind::Grid);
    assert_eq!((canvas, places[2]), ((920.0, 720.0), Rect::new(190.0, 480.0, 100.0, 100.0)));
}

#[test]
fn composed_pictures_are_reduced_and_captioned() {
    let project = templates::compose(&[plain(0xFF00_0000, 900, 900), plain(0xFF00_0000, 100, 100)], TemplateKind::BeforeAfter, Moment::default());
    assert_eq!((project.image.width(), project.image.height()), (320, 244));
    assert_eq!(project.document.items.len(), 4);
    let Kind::Picture { png, .. } = &project.document.items[0].kind else { panic!() };
    assert_eq!(png.image(1000, 1_000_000).unwrap().width(), 200); // deux fois la place, pas plus
    assert_eq!(project.image.pixel(0, 0), 0xFFFF_FFFF);
}
