//! Plusieurs annotations à la fois, ordre, alignement, groupes, rotation, flèches reliées, images ajoutées.
use super::*;
use crow_core::{connectors::relinked, editing::{handles, hit, knob}, geom::vec2, pen::{Pen, sk_point}, render::{flatten, outline, touches}, session::Edge, theme};

/// Petites boîtes : la tolérance aussi.
fn drag(s: &mut Session, from: Point, to: Point, add: bool) { s.press(from, 4.0, add); s.move_to(to, false, &[]); s.release(); }
fn pick(s: &mut Session, at: Point, add: bool) { s.press(at, 4.0, add); s.release(); }
fn small(x: f64, y: f64) -> Annotation { rect(x, y, 20.0, 10.0) }
fn three() -> Session { session(Tool::Select, [small(10.0, 10.0), small(50.0, 10.0), small(200.0, 200.0)]) }

#[test]
fn a_frame_chooses_what_it_contains() {
    let mut s = three();
    drag(&mut s, pt(1.0, 1.0), pt(100.0, 50.0), false);
    assert!(s.selection().len() == 2 && s.selected().is_none() && s.marquee().is_none()); // rien de propre à une seule
    drag(&mut s, pt(190.0, 190.0), pt(250.0, 250.0), true);
    assert_eq!(s.selection().len(), 3);
    pick(&mut s, pt(50.0, 15.0), true); // retire
    assert_eq!(s.selection().len(), 2);
    s.press(pt(1.0, 1.0), 4.0, false);
    s.move_to(pt(100.0, 50.0), false, &[]);
    s.cancel(); // rend l'ancien choix ; l'appui dans le vide l'avait déjà vidé
    assert!(s.selection().is_empty() && s.marquee().is_none());
    drag(&mut s, pt(300.0, 10.0), pt(301.0, 10.0), false); // clic dans le vide
    assert!(s.selection().is_empty() && !s.can_undo());
}

#[test]
fn several_annotations_move_in_one_step() {
    let mut s = three();
    drag(&mut s, pt(1.0, 1.0), pt(100.0, 50.0), false);
    drag(&mut s, pt(10.0, 15.0), pt(17.0, 18.0), false);
    assert_eq!(froms(&s), [pt(17.0, 13.0), pt(57.0, 13.0), pt(200.0, 200.0)]);
    assert_eq!(s.selection().len(), 2);
    pick(&mut s, pt(17.0, 18.0), false); // simple clic : n'en garde qu'une
    assert_eq!(chosen(&s), items(&s)[0]);
    s.undo();
    assert_eq!(froms(&s), [pt(10.0, 10.0), pt(50.0, 10.0), pt(200.0, 200.0)]);
}

#[test]
fn a_style_change_keeps_the_rest_of_each() {
    let other = Annotation { style: Style::filled(Color::BLUE, 12.0, Color::WHITE), ..small(50.0, 10.0) };
    let mut s = session(Tool::Select, [small(10.0, 10.0), other, Annotation::picture(export::png(&photo(40, 30)), pt(0.0, 0.0), pt(40.0, 30.0))]);
    let styles = |s: &Session| items(s).into_iter().map(|a| a.style).collect::<Vec<_>>();
    s.select_all();
    s.set_style(false, |x| x.color = Color::LIME);
    assert_eq!(styles(&s), [Style::new(Color::LIME, 4.0), Style::filled(Color::LIME, 12.0, Color::WHITE), Style::new(Color::default(), 0.0)]);
    s.undo();
    s.select_all();
    s.delete();
    assert!(s.document().items.is_empty());
    s.undo();
    assert_eq!(items(&s).len(), 3);
}

#[test]
fn a_gauge_makes_one_step_however_far_it_slides() {
    let mut s = session(Tool::Select, [small(10.0, 10.0), Annotation { style: Style::new(Color::BLUE, 12.0), ..small(50.0, 10.0) }]);
    let slide = |s: &mut Session, a: u8| s.set_style(true, |x| x.color = x.color.with_alpha(a));
    s.select_all();
    for a in (110..=250).rev().step_by(10) { slide(&mut s, a); }
    assert!(items(&s).iter().all(|a| a.style.color.a == 110)); // visible tout de suite
    s.commit();
    s.undo();
    assert!(items(&s)[0].style == red() && items(&s)[1].style == Style::new(Color::BLUE, 12.0) && !s.can_undo());
    s.select_all();
    slide(&mut s, 50);
    slide(&mut s, 255);
    s.commit();
    assert!(!s.can_undo()); // revenue à son point de départ
}

#[test]
fn order_changes_only_for_the_chosen() {
    let all = [small(0.0, 0.0), small(0.0, 0.0), small(0.0, 0.0), small(0.0, 0.0)];
    let mut s = session(Tool::Select, all.clone());
    let order = |s: &Session| items(s).iter().map(|a| all.iter().position(|b| a.id == b.id).unwrap()).collect::<Vec<_>>();
    s.select_next(1);
    s.reorder(true);
    assert_eq!(order(&s), [1, 2, 3, 0]);
    s.reorder(true); // déjà devant : pas d'étape pour rien
    s.undo();
    assert_eq!(order(&s), [0, 1, 2, 3]);
    s.select_next(-1);
    s.select_next(-1);
    s.reorder(false);
    assert_ne!(order(&s)[0], 0);

    s.select_all(); // le C# perdait celle qu'on verrouille pendant qu'elle est choisie
    s.set_layer(all[1].id, false, true);
    s.reorder(true);
    assert_eq!(items(&s).len(), 4);
}

#[test]
fn a_locked_layer_is_out_of_reach() {
    let mut s = session(Tool::Select, [rect(10.0, 10.0, 40.0, 30.0), rect(100.0, 100.0, 40.0, 30.0)]);
    let first = items(&s)[0].id;
    s.select_all();
    s.set_layer(first, false, true);
    assert!(chosen(&s) == items(&s)[1] && hit(s.document(), pt(10.0, 20.0), 4.0).is_none());
    s.select_all();
    s.delete();
    assert_eq!(only(&s).id, first);
    s.choose(&[first]);
    assert!(s.selection().is_empty());
    s.set_layer(first, false, false);
    s.choose(&[first]);
    assert_eq!(chosen(&s).id, first);
}

#[test]
fn a_theme_recolours_everything_but_what_has_a_meaning() {
    let theme = &theme::built_in()[4];
    let mut s = session(Tool::Select, [Annotation { style: Style::filled(Color::argb(128, 255, 0, 0), 12.0, Color::YELLOW), ..small(10.0, 10.0) }, small(50.0, 10.0), Annotation::text(pt(5.0, 5.0), "a", "Arial", 24.0, red()),
        Annotation::redaction(pt(0.0, 0.0), pt(9.0, 9.0), red()), Annotation { locked: true, ..small(90.0, 10.0) }]);
    s.apply(theme);
    let all = items(&s);
    assert_eq!(all[0].style, Style { shadow: true, ..Style::filled(theme.line.with_alpha(128), 4.0, theme.fill) });
    assert_eq!(all[1].style, Style { shadow: true, ..Style::new(theme.line, 4.0) });
    assert!(all[2].style.color == theme.ink && matches!(&all[2].kind, Kind::Text { font, .. } if *font == theme.font));
    assert_eq!([&all[3].style, &all[4].style], [&red(), &red()]);
    let looks = s.looks(); // et les prochaines
    assert_eq!((looks.common.color, looks.bubble.fill, looks.highlighter.color, &looks.text.font, &looks.mask), (theme.line, Some(theme.fill), theme.accent, &theme.font, &red()));
    s.undo();
    s.select_next(1);
    s.apply(theme); // seulement celle qui est choisie
    assert_eq!(items(&s)[1].style, red());
}

#[test]
fn aligns_to_the_pixel() {
    let mut s = session(Tool::Select, [small(10.0, 10.0), rect(50.0, 40.0, 31.0, 10.0), rect(100.0, 90.0, 20.0, 30.0)]);
    let align = |s: &mut Session, edge| { s.select_all(); s.align(edge); let all = items(s); s.undo(); all };
    assert!(align(&mut s, Edge::Left).iter().all(|a| from(a).x == 10.0));
    assert!(align(&mut s, Edge::Bottom).iter().all(|a| to(a).y == 120.0));
    assert!(align(&mut s, Edge::Center).iter().all(|a| from(a).x.fract() == 0.0 && ((from(a).x + to(a).x) / 2.0 - 65.0).abs() <= 0.5)); // jamais un demi-pixel
    pick(&mut s, pt(10.0, 15.0), false);
    s.align(Edge::Right); // seule : sur l'image
    assert_eq!(to(&chosen(&s)).x, 400.0);
}

#[test]
fn spreads_gaps_evenly() {
    let mut s = session(Tool::Select, [rect(0.0, 0.0, 10.0, 10.0), rect(20.0, 0.0, 30.0, 10.0), rect(90.0, 0.0, 10.0, 10.0), rect(12.0, 100.0, 10.0, 10.0)]);
    pick(&mut s, pt(0.0, 5.0), false);
    pick(&mut s, pt(20.0, 5.0), true);
    assert!(!s.can_spread());
    pick(&mut s, pt(90.0, 5.0), true);
    assert!(s.can_spread());
    s.spread(true);
    assert_eq!(lefts(&s), [0.0, 35.0, 90.0, 12.0]); // 25 de part et d'autre
}

#[test]
fn a_group_acts_as_one() {
    let mut s = three();
    drag(&mut s, pt(1.0, 1.0), pt(100.0, 50.0), false);
    assert!(!s.is_group());
    s.toggle_group();
    assert!(s.is_group());
    s.cancel();
    drag(&mut s, pt(50.0, 15.0), pt(55.0, 15.0), false); // un seul geste sur l'une déplace les deux
    assert_eq!(lefts(&s), [15.0, 55.0, 200.0]);
    s.select_all();
    s.align(Edge::Top); // l'écart dans le groupe ne change pas
    assert_eq!(froms(&s), [pt(15.0, 10.0), pt(55.0, 10.0), pt(200.0, 10.0)]);
    pick(&mut s, pt(15.0, 15.0), false);
    s.duplicate();
    assert!(s.is_group() && s.selection().len() == 2); // les copies, sans les originaux
    let groups: std::collections::HashSet<_> = items(&s).iter().filter_map(|a| a.group).collect();
    assert_eq!(groups.len(), 2);
    s.toggle_group();
    assert!(s.selection().iter().all(|a| a.group.is_none()));
}

#[test]
fn the_knob_turns_and_steadies() {
    let mut s = session(Tool::Select, [rect(100.0, 100.0, 100.0, 50.0)]);
    s.select_next(1);
    let at = knob(&chosen(&s), 12.0, s.document().crop).unwrap();
    assert!(at == pt(150.0, 88.0) && s.on_knob(at, 4.0));
    s.press(at, 4.0, false);
    s.move_to(pt(250.0, 127.0), false, &[]); // presque à droite
    assert_eq!(chosen(&s).angle, 90.0);
    s.move_to(pt(190.0, 85.0), true, &[]);
    assert_eq!(chosen(&s).angle, 45.0);
    s.release();
    assert_eq!(from(&chosen(&s)), pt(100.0, 100.0));
    s.undo();
    assert!(only(&s).angle == 0.0 && !s.can_undo());

    let crop = PixelRect::new(0, 0, 400, 300);
    assert_eq!(knob(&small(100.0, 0.0), 12.0, crop), Some(pt(110.0, 22.0))); // dessous, où l'on peut la prendre
    for a in [Annotation::arrow(pt(0.0, 0.0), pt(50.0, 50.0), red()), Annotation::redaction(pt(0.0, 0.0), pt(50.0, 50.0), red())] { assert_eq!(knob(&a, 12.0, crop), None); }
}

#[test]
fn a_turned_shape_is_aimed_at_and_resized_as_seen() {
    let shape = Annotation { angle: 30.0, ..rect(100.0, 100.0, 100.0, 50.0) };
    let (before, by) = (handles(&shape), vec2(20.0, 35.0));
    let after = handles(&shape.resized(7, before[7] + by, false));
    assert!((after[0] - before[0]).length() < 1e-9 && (after[7] - before[7] - by).length() < 1e-9);
    let upright = Annotation { angle: 90.0, ..rect(100.0, 100.0, 100.0, 10.0) };
    assert!(touches(&upright, pt(155.0, 60.0), 2.0) && !touches(&upright, pt(100.0, 105.0), 2.0));
}

#[test]
fn a_big_picture_fits_and_keeps_its_shape() {
    let png = |width, height| plain(0xFFFF_0000, width, height).to_png();
    let mut s = session(Tool::Arrow, []);
    assert!(s.insert(png(800, 400), pt(390.0, 10.0)).unwrap() && s.tool() == Tool::Select);
    assert_eq!(chosen(&s).span(), Some((pt(0.0, 0.0), pt(400.0, 200.0))));
    drag(&mut s, pt(400.0, 200.0), pt(200.0, 180.0), false); // par un coin : jamais déformée
    let size = to(&chosen(&s)) - from(&chosen(&s));
    assert!(size.x == size.y * 2.0 && size.x < 400.0);
    for _ in 0..2 { assert!(s.insert(png(10, 10), pt(50.0, 50.0)).unwrap()); }
    assert_eq!(froms(&s)[2] - froms(&s)[1], vec2(16.0, 16.0)); // collée deux fois : les deux se voient
    assert!(s.insert(vec![1, 2, 3], pt(50.0, 50.0)).is_err() && items(&s).len() == 3);
}

#[test]
fn a_piece_becomes_an_object_in_place_without_what_is_masked() {
    let mut s = Session::new(doc(400, 300, [Annotation::redaction(pt(395.0, 20.0), pt(400.0, 30.0), Style::new(Color::NAVY, 0.0)), rect(380.0, 25.0, 15.0, 10.0)]), photo(400, 300), Looks::new(red()));
    s.set_tool(Tool::Piece);
    s.press(pt(390.4, 20.2), 4.0, false);
    s.move_to(pt(450.0, 40.5), false, &[]);
    s.release();
    let piece = chosen(&s);
    assert!(piece.span() == Some((pt(390.0, 20.0), pt(400.0, 41.0))) && s.tool() == Tool::Select); // pixels entiers, sans sortir de l'image
    let Kind::Picture { png, .. } = &piece.kind else { panic!() };
    let pixels = render::picture_image(png).unwrap();
    for y in 0..21 { for x in 0..10 { assert_eq!(pixels.pixel(x, y), if x >= 5 && y < 10 { 0xFF00_0080 } else { s.image().pixel(390 + x, 20 + y) }, "{x},{y}"); } } // ni le secret, ni l'annotation
    s.undo();
    assert_eq!(items(&s).len(), 2);
}

/// Annotations, masques et images restent sur ce qu'ils couvrent, dans n'importe quelle suite de rotations et de retournements.
#[test]
fn the_image_turns_with_everything_on_it() {
    let photo = photo(40, 30);
    let patch = patch::around(&photo, pt(1.0, 1.0), Style::new(Color::NAVY, 4.0)).unwrap();
    let picture = Annotation::picture(export::png(&photo), pt(20.0, 18.0), pt(60.0, 48.0));
    let d = Document { crop: PixelRect::new(2, 4, 30, 20), ..doc(40, 30, [patch, Annotation::redaction(pt(5.0, 6.0), pt(12.0, 8.0), red()), Annotation::effect(EffectKind::Pixelate, pt(16.0, 10.0), pt(26.0, 20.0), 50.0, red()), Annotation { style: Style::new(Color::LIME, 2.0), ..rect(14.0, 6.0, 10.0, 4.0) }, picture]) };
    let mut s = Session::new(d.clone(), photo.clone(), Looks::new(red()));
    let mut expected = flatten(&d, &photo);
    for flip in [false, true, false, false, true, true, false, true] {
        s.turn_image(flip);
        expected = render::turned(&expected, if flip { 0 } else { 1 }, flip);
        let now = flatten(s.document(), &photo);
        assert_eq!((now.width(), now.height()), (expected.width(), expected.height()));
        assert!(now.pixels().iter().zip(expected.pixels()).all(|(a, b)| (0..4).all(|i| (a >> (i * 8) & 255).abs_diff(b >> (i * 8) & 255) <= 2)));
    }
    for _ in 0..8 { s.undo(); }
    assert!(!s.can_undo() && flatten(s.document(), &photo) == flatten(&d, &photo));
}

#[test]
fn text_stays_readable_when_the_image_turns() {
    let text = |x, y| Annotation::text(pt(x, y), "Lisible", "Segoe UI", 20.0, red());
    let turned = doc(400, 300, [text(100.0, 100.0)]).turned(false);
    let (before, now) = (editing::center(&text(100.0, 100.0)), &turned.items[0]);
    assert!(now.angle == 0.0 && (editing::center(now) - pt(300.0 - before.y, before.x)).length() < 1e-9);
    let mut bubble = text(5.0, 5.0);
    if let Kind::Text { balloon, .. } = &mut bubble.kind { *balloon = Some(Balloon { tail: pt(50.0, 60.0), oval: false }); }
    let corners = doc(400, 300, [text(5.0, 280.0), bubble]).turned(false);
    assert!(corners.items.iter().all(|a| Rect::new(0.0, 0.0, 300.0, 400.0).contains_rect(render::box_of(a)))); // pas coupé par le bord
    assert!(matches!(corners.items[1].kind, Kind::Text { balloon: Some(Balloon { tail, .. }), .. } if tail == pt(240.0, 50.0)));
}

// ---- Flèches reliées et aimantation
fn magnetic(items: impl Into<Vec<Annotation>>) -> Session { let mut s = Session::new(doc(1000, 800, items), plain(0xFFFF_FFFF, 1000, 800), Looks::new(red())); s.magnetic = true; s }
fn block(x: f64, y: f64) -> Annotation { Annotation { style: Style::filled(Color::RED, 4.0, Color::WHITE), ..rect(x, y, 100.0, 60.0) } }
/// Deux boîtes côte à côte et une flèche tracée de l'une à l'autre.
fn pair() -> Session {
    let mut s = magnetic([block(100.0, 100.0), block(400.0, 100.0)]);
    s.set_tool(Tool::Arrow);
    super::drag(&mut s, pt(150.0, 120.0), pt(450.0, 140.0));
    s.set_tool(Tool::Select);
    s
}
fn arrow(s: &Session) -> Annotation { items(s).into_iter().find(is_arrow).unwrap() }

#[test]
fn an_arrow_drawn_from_shape_to_shape_is_linked_and_follows() {
    let mut s = pair();
    let ids = [items(&s)[0].id, items(&s)[1].id];
    assert_eq!(arrow(&s).links(), (Some(ids[0]), Some(ids[1])));
    assert_eq!(arrow(&s).span(), Some((pt(202.0, 130.0), pt(398.0, 130.0)))); // au bord du contour, épaisseur comprise
    s.choose(&[arrow(&s).id]);
    assert_eq!(s.linked().iter().map(|a| a.id).collect::<Vec<_>>(), ids);
    super::drag(&mut s, pt(450.0, 150.0), pt(450.0, 550.0));
    assert!(to(&arrow(&s)).y > 450.0 && from(&arrow(&s)).y > 130.0, "{:?}", arrow(&s));
    s.undo();
    assert!(to(&arrow(&s)) == pt(398.0, 130.0) && s.document().format_version() == 7);
    assert_eq!(json::read(&json::write(s.document()).unwrap()).unwrap().items, s.document().items); // le lien survit au projet
    let mut bad = rect(0.0, 0.0, 9.0, 9.0);
    *bad.links_mut().unwrap().0 = Some(Guid::new());
    assert!(json::read(&json::write(&doc(50, 50, [bad])).unwrap()).is_err()); // et n'appartient qu'aux traits
}

#[test]
fn a_deleted_shape_frees_the_end() {
    let mut s = pair();
    click(&mut s, pt(120.0, 150.0));
    s.delete();
    assert!(arrow(&s).span() == Some((pt(202.0, 130.0), pt(398.0, 130.0))) && matches!(arrow(&s).links(), (None, Some(_))));
    s.undo();
    assert!(arrow(&s).links().0.is_some());
}

#[test]
fn a_moved_group_keeps_its_links() {
    let mut s = magnetic((0..5).map(|i| rect(50.0 + 150.0 * i as f64, 100.0, 100.0, 60.0)).collect::<Vec<_>>());
    let links = |s: &Session| items(s).iter().filter(|a| is_arrow(a)).map(|a| a.links()).collect::<Vec<_>>();
    s.select_all();
    assert!(s.can_connect());
    s.connect();
    let before = links(&s);
    assert!(before.len() == 4 && s.selection().len() == 4);
    s.select_all();
    s.toggle_group();
    s.nudge(vec2(10.0, 33.0));
    s.commit();
    assert_eq!((links(&s), arrow(&s).span()), (before, Some((pt(162.0, 163.0), pt(208.0, 163.0)))));
}

#[test]
fn copies_are_linked_to_each_other() {
    let mut s = pair();
    s.select_all();
    s.duplicate();
    let copies: Vec<_> = s.selection().into_iter().cloned().collect();
    assert_eq!(copies[2].links(), (Some(copies[0].id), Some(copies[1].id)));
    click(&mut s, pt(1.0, 1.0));
    click(&mut s, pt(300.0, 130.0)); // la flèche d'origine seule : sa copie est libre
    s.duplicate();
    assert!(is_arrow(&chosen(&s)) && chosen(&s).links() == (None, None));
}

#[test]
fn an_arrow_moved_alone_comes_off() {
    let mut s = pair();
    super::drag(&mut s, pt(300.0, 130.0), pt(300.0, 330.0));
    assert_eq!((arrow(&s).links(), from(&arrow(&s))), ((None, None), pt(202.0, 330.0)));
}

#[test]
fn an_arrow_may_point_inside_an_empty_frame() {
    let mut s = magnetic([rect(100.0, 100.0, 600.0, 400.0)]);
    s.set_tool(Tool::Arrow);
    super::drag(&mut s, pt(300.0, 300.0), pt(400.0, 350.0));
    assert_eq!((arrow(&s).links(), to(&arrow(&s))), ((None, None), pt(400.0, 350.0)));
    s.undo();
    s.magnetic = false; // Ctrl maintenu
    super::drag(&mut s, pt(300.0, 300.0), pt(702.0, 300.0));
    assert_eq!(arrow(&s).links(), (None, None));
}

#[test]
fn ends_stop_at_any_outline() {
    for (shape, angle) in [(ShapeKind::Ellipse, 0.0), (ShapeKind::Diamond, 0.0), (ShapeKind::Star, 20.0)] {
        let (a, b) = (Annotation { angle, ..Annotation::shape(shape, pt(100.0, 100.0), pt(200.0, 200.0), red()) }, rect(600.0, 420.0, 100.0, 60.0));
        let link = Annotation::new(Kind::Arrow { from: pt(0.0, 0.0), to: pt(0.0, 0.0), both: false, start: Some(a.id), end: Some(b.id) }, red());
        let end = from(&relinked(doc(1000, 800, [a.clone(), b, link])).items[2]);
        assert!(Pen::new(Color::BLACK, 8.0).outline(&outline(&a)).contains(sk_point(end)) && !outline(&a).contains(sk_point(end)), "{shape:?} {end:?}");
    }
}

#[test]
fn moving_aligns_with_a_neighbour() {
    let mut s = magnetic([rect(100.0, 100.0, 100.0, 60.0), rect(400.0, 300.0, 100.0, 60.0)]);
    s.press(pt(400.0, 320.0), REACH, false);
    s.move_to(pt(300.0, 124.0), false, &[]); // 104 au lieu de 100
    assert!(froms(&s)[1] == pt(300.0, 100.0) && !s.guides().is_empty());
    s.magnetic = false;
    s.move_to(pt(300.0, 124.0), false, &[]);
    assert!(froms(&s)[1] == pt(300.0, 104.0) && s.guides().is_empty());
    s.release();

    let mut s = magnetic([rect(100.0, 100.0, 100.0, 60.0)]); // tracer et agrandir aussi
    s.set_tool(Tool::Rectangle);
    super::drag(&mut s, pt(300.0, 100.0), pt(380.0, 157.0));
    assert_eq!(to(&items(&s)[1]), pt(380.0, 160.0));
    super::drag(&mut s, pt(380.0, 130.0), pt(497.0, 133.0)); // poignée de droite : seule la largeur change, attirée par le milieu de l'image
    assert_eq!(to(&items(&s)[1]), pt(500.0, 160.0));
}

/// Le C# s'alignait et se reliait aussi à ce qui est masqué.
#[test]
fn nothing_snaps_to_what_is_hidden() {
    let hidden = Annotation { hidden: true, ..block(100.0, 100.0) };
    let mut s = magnetic([hidden, rect(400.0, 300.0, 100.0, 60.0)]);
    super::drag(&mut s, pt(400.0, 320.0), pt(300.0, 124.0));
    assert_eq!(froms(&s)[1], pt(300.0, 104.0));
    s.set_tool(Tool::Arrow);
    super::drag(&mut s, pt(150.0, 120.0), pt(150.0, 400.0));
    assert_eq!(arrow(&s).links(), (None, None));
}

/// Une flèche déjà à sa place reste reliée quand on aligne les autres ; le C# la détachait.
#[test]
fn aligning_others_keeps_an_arrow_that_does_not_move() {
    let mut s = pair();
    let mut low = small(700.0, 600.0);
    low.style = red();
    let (link, other) = (arrow(&s), low.id);
    s.note(|d| { let mut d = d.clone(); d.items.push(std::sync::Arc::new(low)); d });
    s.choose(&[link.id, other]);
    s.align(Edge::Left);
    assert!(from(&items(&s)[3]).x < 300.0);
    assert_eq!(arrow(&s).links(), link.links());
}
