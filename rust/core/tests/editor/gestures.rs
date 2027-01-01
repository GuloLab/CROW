//! Viser, tracer, effacer, recadrer, écrire.
use super::*;
use crow_core::{editing::{handles, hit, simplify}, geom::vec2, render::{box_of, color_at, flatten, oriented, outline_bounds, readable, touches}, session::{StyleUse, hides}, settings::{EffectLook, TextLook}};
use std::time::Instant;

const MARKER: Style = Style::new(Color::YELLOW, 24.0);
const AMBER: Color = Color::rgb(0xFF, 0xB0, 0);
fn thin() -> Style { Style::new(Color::RED, 2.0) }
fn look(font: &str, size: f64) -> TextLook { TextLook { font: font.into(), size, ..Default::default() } }
fn draw(s: &mut Session, constrain: bool, path: &[Point]) { s.press(path[0], REACH, false); for p in &path[1..] { s.move_to(*p, constrain, &[]); } s.release(); }
fn note(x: f64, y: f64, text: &str, size: f64) -> Annotation { Annotation::text(pt(x, y), text, "Segoe UI", size, red()) }

// ---- Viser
#[test]
fn a_thin_line_is_easy_to_grab() {
    let d = doc(400, 400, [line(0.0, 50.0, 100.0, 50.0)]);
    for (x, y, reached) in [(50.0, 53.0, true), (50.0, 56.0, false), (103.0, 50.0, true), (110.0, 50.0, false)] { assert_eq!(hit(&d, pt(x, y), 4.0).is_some(), reached, "{x},{y}"); }
    let mut dotted = line(0.0, 50.0, 100.0, 50.0);
    dotted.style = Style { dash: Dash::Dotted, ..Style::new(Color::RED, 8.0) };
    assert!((0..100).all(|x| touches(&dotted, pt(x as f64, 50.0), 1.0))); // les vides d'un pointillé en font partie
}

#[test]
fn inside_counts_only_when_filled_and_the_topmost_wins() {
    let empty = Annotation::shape(ShapeKind::Rectangle, pt(200.0, 100.0), pt(0.0, 0.0), thin()); // tracé à l'envers
    let solid = Annotation::shape(ShapeKind::Ellipse, pt(20.0, 20.0), pt(120.0, 80.0), Style::filled(Color::RED, 2.0, Color::BLUE));
    let (line, arrow) = (line(0.0, 50.0, 100.0, 50.0), Annotation::arrow(pt(0.0, 0.0), pt(100.0, 0.0), thin()));
    let top = |items: &[&Annotation], x: f64, y: f64, tolerance: f64| hit(&doc(400, 400, items.iter().map(|a| Annotation::clone(a)).collect::<Vec<_>>()), pt(x, y), tolerance).map(|a| a.id);
    assert_eq!((top(&[&empty], 100.0, 50.0, 4.0), top(&[&empty], 100.0, 2.0, 4.0)), (None, Some(empty.id)));
    assert_eq!((top(&[&solid], 70.0, 50.0, 4.0), top(&[&solid], 22.0, 22.0, 1.0)), (Some(solid.id), None)); // coin du cadre, hors de l'ellipse
    assert_eq!(top(&[&arrow], 95.0, 1.0, 1.0), Some(arrow.id)); // dans la pointe
    assert_eq!([top(&[&line, &solid], 70.0, 50.0, 4.0), top(&[&solid, &line], 70.0, 50.0, 4.0), top(&[&line, &empty], 70.0, 50.0, 4.0)], [Some(solid.id), Some(line.id), Some(line.id)]);

    let mask = Annotation::redaction(pt(0.0, 0.0), pt(50.0, 50.0), red());
    let shape = Annotation::shape(ShapeKind::Rectangle, pt(0.0, 0.0), pt(80.0, 80.0), Style::filled(Color::RED, 2.0, Color::RED));
    let blur = Annotation::effect(EffectKind::Blur, pt(0.0, 0.0), pt(100.0, 79.0), 8.0, red());
    assert_eq!([25.0, 65.0, 95.0].map(|x| top(&[&mask, &shape, &blur], x, 25.0, 2.0)), [Some(mask.id), Some(shape.id), Some(blur.id)]); // dans l'ordre où l'on voit
}

#[test]
fn every_handle_moves_only_its_side() {
    let shape = Annotation::shape(ShapeKind::Rectangle, pt(200.0, 100.0), pt(0.0, 0.0), thin());
    for (i, h) in handles(&shape).into_iter().enumerate() {
        let moved = shape.resized(i, h + vec2(7.0, 9.0), false);
        let r = Rect::between(from(&moved), to(&moved));
        assert_eq!((r.left(), r.right()), if h.x == 0.0 { (7.0, 200.0) } else if h.x == 200.0 { (0.0, 207.0) } else { (0.0, 200.0) });
        assert_eq!((r.top(), r.bottom()), if h.y == 0.0 { (9.0, 100.0) } else if h.y == 100.0 { (0.0, 109.0) } else { (0.0, 100.0) }); // un milieu ne bouge que dans un sens
        assert_eq!(moved.resized(i, h, false), shape);
    }
    assert_eq!(shape.resized(7, pt(150.0, 130.0), true).span(), Some((pt(200.0, 100.0), pt(150.0, 150.0)))); // Maj : carré, le coin opposé ne bouge pas
    let arrow = Annotation::arrow(pt(0.0, 0.0), pt(100.0, 0.0), thin());
    for (at, snapped) in [(pt(100.0, 10.0), pt(100.0, 0.0)), (pt(60.0, 50.0), pt(55.0, 55.0)), (pt(-3.0, 80.0), pt(0.0, 80.0))] { assert_eq!(to(&arrow.resized(1, at, true)), snapped); }
}

// ---- Formes
#[test]
fn drawing_is_one_step_and_selects_the_shape() {
    let mut s = session(Tool::Arrow, []);
    draw(&mut s, false, &[pt(10.4, 10.0), pt(30.0, 30.0), pt(50.0, 40.0), pt(90.0, 60.0)]);
    let arrow = only(&s);
    assert!(is_arrow(&arrow) && arrow.span() == Some((pt(10.0, 10.0), pt(90.0, 60.0))) && chosen(&s) == arrow);
    s.undo();
    assert!(s.document().items.is_empty() && s.selected().is_none() && !s.can_undo());
    s.redo();
    assert_eq!(only(&s), arrow);

    let mut s = session(Tool::Line, []); // ce qu'on vient de tracer se déplace avec le même outil
    drag(&mut s, pt(10.0, 10.0), pt(110.0, 10.0));
    drag(&mut s, pt(60.0, 10.0), pt(60.0, 40.0));
    assert_eq!(from(&only(&s)), pt(10.0, 40.0));
}

#[test]
fn a_click_selects_and_changes_nothing() {
    for tool in [Tool::Select, Tool::Rectangle] {
        let line = line(0.0, 50.0, 100.0, 50.0);
        let mut s = session(tool, [line.clone()]);
        drag(&mut s, pt(50.0, 51.0), pt(52.0, 52.0)); // main qui tremble
        assert!(chosen(&s) == line && !s.can_undo());
        click(&mut s, pt(300.0, 300.0));
        assert!(s.selected().is_none() && !s.can_undo());
    }
}

#[test]
fn move_resize_restyle_duplicate_and_delete_are_one_step_each() {
    let line = line(0.0, 50.0, 100.0, 50.0);
    let mut s = session(Tool::Select, [line.clone()]);
    drag(&mut s, pt(50.0, 50.0), pt(60.0, 70.0));
    assert_eq!(chosen(&s), spanning(&line, pt(10.0, 70.0), pt(110.0, 70.0)));
    drag(&mut s, pt(110.0, 70.0), pt(120.0, 100.0)); // par la poignée
    assert_eq!(chosen(&s), spanning(&line, pt(10.0, 70.0), pt(120.0, 100.0)));
    let filled = Style::filled(Color::RED, 2.0, Color::BLUE);
    s.set_style(false, |x| *x = filled.clone());
    assert_eq!(chosen(&s).style, filled);
    s.duplicate();
    assert!(items(&s).len() == 2 && items(&s)[0].id != items(&s)[1].id);
    s.delete();
    assert_eq!(only(&s).id, line.id);
    for _ in 0..5 { assert!(s.can_undo()); s.undo(); }
    assert!(!s.can_undo() && only(&s) == line);
}

#[test]
fn escape_abandons_the_gesture_then_the_selection() {
    let line = line(0.0, 50.0, 100.0, 50.0);
    let mut s = session(Tool::Select, [line.clone()]);
    s.press(pt(50.0, 50.0), REACH, false);
    s.move_to(pt(90.0, 90.0), false, &[]);
    s.cancel();
    s.move_to(pt(99.0, 99.0), false, &[]); // bouton encore enfoncé
    s.release();
    assert!(only(&s) == line && !s.can_undo() && chosen(&s) == line);
    s.cancel();
    assert!(s.selected().is_none());
}

/// Ce sur quoi compte la fenêtre pour ne redessiner que s'il le faut.
#[test]
fn the_revision_changes_only_with_what_is_shown() {
    let mut s = session(Tool::Select, [rect(10.0, 10.0, 40.0, 30.0)]);
    let start = s.revision();
    s.move_to(pt(50.0, 50.0), false, &[]); // aucun geste
    s.release();
    assert_eq!(s.revision(), start);
    s.press(pt(10.0, 20.0), REACH, false);
    let pressed = s.revision();
    s.move_to(pt(11.0, 20.0), false, &[]); // main qui tremble
    assert!(pressed != start && s.revision() == pressed);
    s.move_to(pt(40.0, 20.0), false, &[]);
    assert_ne!(s.revision(), pressed);
    let (shown, moved) = (s.document().clone(), s.revision());
    assert!(std::sync::Arc::ptr_eq(&shown, s.document()) && std::sync::Arc::ptr_eq(&shown, &s.shown()) && s.revision() == moved); // lire ne copie rien
}

// ---- Dessins
#[test]
fn one_gesture_is_one_undo_and_crossing_strokes_stay_in_place() {
    let mut s = session(Tool::Pen, []);
    draw(&mut s, false, &[pt(50.0, 50.0), pt(70.0, 80.0), pt(100.0, 50.0)]);
    draw(&mut s, false, &[pt(70.0, 80.0), pt(70.0, 120.0)]); // part du premier trait
    click(&mut s, pt(72.0, 82.0)); // un point
    assert_eq!(items(&s).iter().map(|a| points(a).len()).collect::<Vec<_>>(), [3, 2, 1]);
    assert!(s.selected().is_none());
    for _ in 0..3 { s.undo(); }
    assert!(s.document().items.is_empty() && !s.can_undo());

    s.press(pt(10.0, 10.0), REACH, false);
    s.move_to(pt(90.0, 90.0), false, &[]);
    s.cancel();
    s.release();
    assert!(s.document().items.is_empty());
    draw(&mut s, true, &[pt(10.0, 100.0), pt(60.0, 120.0), pt(200.0, 106.0)]); // Maj : ligne droite
    assert_eq!(points(&only(&s)), [pt(10.0, 100.0), pt(200.0, 100.0)]);
}

#[test]
fn a_highlighter_has_its_own_style() {
    let mut s = with(400, Tool::Highlighter, Looks { highlighter: MARKER, ..Looks::new(red()) }, []);
    assert_eq!(*s.style(), MARKER);
    drag(&mut s, pt(50.0, 50.0), pt(150.0, 50.0));
    s.set_style(false, |x| x.thickness = 16.0); // pour le prochain : aucun n'est choisi
    assert_eq!(items(&s)[0].style, MARKER);
    s.set_tool(Tool::Arrow);
    assert_eq!(*s.style(), red());
    drag(&mut s, pt(50.0, 200.0), pt(150.0, 200.0));
    assert_eq!(items(&s)[1].style, red());
    s.set_tool(Tool::Select);
    click(&mut s, pt(100.0, 50.0));
    assert!(chosen(&s) == items(&s)[0] && *s.style() == MARKER);
    s.set_style(false, |x| x.color = Color::LIME);
    assert_eq!(items(&s)[0].style, Style::new(Color::LIME, 24.0));
    s.set_tool(Tool::Rectangle);
    assert!(s.selected().is_none() && *s.style() == red());
}

#[test]
fn a_highlighter_crossing_itself_keeps_one_tint() {
    let path = [pt(20.0, 100.0), pt(180.0, 100.0), pt(180.0, 20.0), pt(100.0, 20.0), pt(100.0, 180.0), pt(100.0, 60.0)]; // croisement et aller-retour
    let flat = flatten(&doc(200, 200, [Annotation::stroke(true, &path, MARKER)]), &plain(0xFFFF_FFFF, 200, 200));
    let tint = flat.pixel(50, 100);
    assert!(tint != 0xFFFF_FFFF && [(100, 100), (100, 150), (180, 100)].iter().all(|(x, y)| flat.pixel(*x, *y) == tint)); // au croisement, repassé, à l'angle
    assert!((140..=165).contains(&(tint & 255)), "{tint:X}"); // l'image reste visible dessous
}

#[test]
fn a_simplified_stroke_stays_within_half_a_pixel() {
    let raw: Vec<_> = (0..5000).map(|i| { let i = i as f64; pt(geom::round(200.0 + i / 30.0 * (i * 0.01).cos()), geom::round(200.0 + i / 30.0 * (i * 0.01).sin())) }).collect(); // souris : pixels entiers
    let kept = simplify(&raw, 0.5);
    assert!((10..=1500).contains(&kept.len()) && kept[0] == raw[0] && kept.last() == raw.last(), "{}", kept.len());
    let distance = |p: Point, a: Point, b: Point| { let ab = b - a; (p - (a + ab * if ab.length_squared() == 0.0 { 0.0 } else { ((p - a).dot(ab) / ab.length_squared()).clamp(0.0, 1.0) })).length() };
    assert!(raw.iter().all(|p| kept.windows(2).any(|k| distance(*p, k[0], k[1]) <= 0.5 + 1e-9)));
    assert_eq!(simplify(&[0.0, 40.0, 100.0, 70.0, 50.0].map(|x| pt(x, 0.0)), 0.5), [0.0, 100.0, 50.0].map(|x| pt(x, 0.0))); // aller-retour
}

#[test]
fn a_stroke_is_moved_and_stretched() {
    let a = Annotation::stroke(false, &[pt(10.0, 10.0), pt(50.0, 30.0), pt(90.0, 10.0), pt(50.0, 50.0)], Style::filled(Color::RED, 4.0, Color::BLUE));
    assert!(touches(&a, pt(30.0, 22.0), 4.0) && !touches(&a, pt(50.0, 18.0), 4.0)); // entouré, mais un trait n'a pas d'intérieur
    assert_eq!(points(&a.moved(vec2(5.0, 7.0)))[0], pt(15.0, 17.0));
    for (i, h) in handles(&a).into_iter().enumerate() {
        let back = a.resized(i, h + vec2(8.0, 8.0), false).resized(i, h, false);
        assert!(points(&back).iter().zip(points(&a)).all(|(p, q)| (*p - q).length() < 1e-6));
    }
    assert_eq!(points(&a.resized(7, pt(170.0, 60.0), true)), [pt(10.0, 10.0), pt(90.0, 50.0), pt(170.0, 10.0), pt(90.0, 90.0)]); // deux fois plus large : deux fois plus haut
    let straight = Annotation::stroke(true, &[pt(10.0, 10.0), pt(90.0, 10.0)], MARKER);
    assert_eq!(points(&straight.resized(1, pt(120.0, 14.0), true)), [pt(10.0, 10.0), pt(120.0, 10.0)]);
    let flat = Annotation::stroke(true, &[pt(10.0, 10.0), pt(90.0, 10.0), pt(40.0, 10.0)], MARKER);
    assert!(points(&flat.resized(7, pt(120.0, 40.0), false)).iter().all(|p| p.y == 10.0)); // sans hauteur : rien à étirer
}

/// Le coût de chaque point ajouté à un tracé déjà long, sans l'affichage.
#[test]
fn a_long_stroke_is_cheap_to_extend() {
    let mut s = session(Tool::Pen, []);
    s.press(pt(0.0, 0.0), REACH, false);
    s.move_to(pt(0.0, 0.0), false, &(0..5000).map(|i| pt((i % 400) as f64, i as f64 / 13.0)).collect::<Vec<_>>());
    let watch = Instant::now();
    for i in 0..100 { s.move_to(pt(i as f64, 399.0), false, &[]); }
    assert!(watch.elapsed().as_millis() < 300, "{:?} pour 100 points", watch.elapsed());
    s.release();
    only(&s);
}

// ---- Gomme et remplissage
fn across() -> Annotation { Annotation::stroke(false, &[pt(0.0, 100.0), pt(200.0, 100.0)], red()) }
fn cut(parts: &[Annotation]) -> Vec<f64> { parts.iter().filter(|a| matches!(a.kind, Kind::Stroke { .. })).flat_map(points).map(|p| (p.x * 1e6).round() / 1e6).collect() }

#[test]
fn a_hole_cuts_a_stroke_in_two() {
    let line = across();
    let rest = line.erased(pt(100.0, 100.0), 8.0).unwrap();
    assert_eq!(cut(&rest), [0.0, 90.0, 110.0, 200.0]); // gomme et demi-épaisseur
    assert!(rest[0].id == line.id && rest[1].id != line.id);
    assert!(line.erased(pt(100.0, 111.0), 8.0).is_none()); // à côté
    assert_eq!(cut(&line.erased(pt(0.0, 100.0), 8.0).unwrap()), [10.0, 200.0]); // un bout

    let wide = Annotation::stroke(true, &points(&line), MARKER);
    assert!(wide.erased(pt(100.0, 117.0), 8.0).is_none());
    let rest = wide.erased(pt(100.0, 115.0), 8.0).unwrap();
    assert!(points(&rest[1])[0].x - points(&rest[0])[points(&rest[0]).len() - 1].x >= 24.0); // deux bouts ronds de 12

    for small in [&[pt(5.0, 5.0)][..], &[pt(5.0, 5.0), pt(5.0, 5.0), pt(8.0, 5.0)]] { assert_eq!(Annotation::stroke(false, small, red()).erased(pt(6.0, 6.0), 8.0), Some(vec![])); } // deux points confondus compris
}

#[test]
fn a_fast_gesture_erases_everything_on_its_way_in_one_step() {
    let all = vec![across(), rect(20.0, 20.0, 160.0, 160.0), Annotation::stroke(false, &[pt(0.0, 50.0), pt(200.0, 50.0)], red())];
    let mut s = with(200, Tool::Eraser, Looks::new(red()), all.clone());
    drag(&mut s, pt(100.0, 5.0), pt(100.0, 195.0)); // rien au départ : le geste emporte les dessins, pas le cadre qu'il croise
    assert_eq!(cut(&items(&s)).iter().map(|x| x.round()).collect::<Vec<_>>(), [0.0, 90.0, 110.0, 200.0, 0.0, 90.0, 110.0, 200.0]);
    assert_eq!(items(&s)[2], all[1]); // l'ordre est gardé
    s.undo();
    assert_eq!(items(&s), all);
}

#[test]
fn an_eraser_click_removes_another_annotation_and_only_it() {
    let all = vec![across(), rect(20.0, 20.0, 160.0, 160.0)];
    let mut s = with(200, Tool::Eraser, Looks::new(red()), all.clone());
    drag(&mut s, pt(20.0, 60.0), pt(100.0, 100.0)); // passe sur le trait
    assert_eq!(items(&s), all[..1]);
    click(&mut s, pt(150.0, 10.0)); // dans le vide
    s.undo();
    assert_eq!(items(&s), all); // aucune étape pour rien

    s.press(pt(100.0, 100.0), REACH, false);
    assert_eq!(items(&s).len(), 3);
    s.cancel(); // Échap rend ce qui a été effacé
    s.release();
    assert!(items(&s) == all && !s.can_undo());
}

#[test]
fn a_fill_reaches_inside_an_empty_shape() {
    let amber = || Looks { fill: Style::new(AMBER, 4.0), ..Looks::new(red()) };
    let mut s = with(200, Tool::Fill, amber(), [across(), rect(20.0, 20.0, 160.0, 160.0)]);
    s.fill_at(pt(60.0, 60.0), 4.0);
    assert_eq!(items(&s)[1].style, Style::filled(Color::RED, 4.0, AMBER));
    let mut s = with(200, Tool::Fill, amber(), [across()]);
    s.fill_at(pt(60.0, 100.0), 4.0);
    assert_eq!(only(&s).style, Style::new(AMBER, 4.0));
}

/// Deux carrés blancs séparés par une colonne noire, avec un trou noir dans le premier.
fn squares() -> Bitmap { Bitmap::from_pixels(&(0..210).map(|i| if i % 21 == 10 || i == 4 * 21 + 4 { 0xFF00_0000 } else if i % 2 == 0 { 0xFFFF_FFFF } else { 0xFFF0_F0F0u32 }).collect::<Vec<_>>(), 21) } // blanc pas tout à fait uni

#[test]
fn a_fill_covers_one_zone_of_the_image_and_nothing_else() {
    let mut s = Session::new(doc(21, 10, []), squares(), Looks { fill: Style::new(AMBER, 4.0), ..Looks::new(red()) });
    s.set_tool(Tool::Fill);
    for outside in [pt(-1.0, 3.0), pt(3.0, 10.0)] { s.fill_at(outside, 0.0); }
    assert!(!s.can_undo());
    s.fill_at(pt(2.5, 3.5), 0.0);
    let patch = only(&s);
    assert!(matches!(patch.kind, Kind::Patch { .. }) && patch.span() == Some((pt(0.0, 0.0), pt(10.0, 10.0))));
    let colors = |d: &Document| [(0.0, 0.0), (9.0, 9.0), (4.0, 4.0), (10.0, 5.0), (12.0, 0.0)].map(|(x, y)| color_at(d, &squares(), pt(x, y)).unwrap());
    assert_eq!(colors(s.document()), [AMBER, AMBER, Color::BLACK, Color::BLACK, Color::WHITE]);
    assert_eq!(colors(&json::read(&json::write(s.document()).unwrap()).unwrap()), colors(s.document()));
    assert!(touches(&patch, pt(0.5, 0.5), 0.0) && !touches(&patch, pt(4.5, 4.5), 3.0)); // son trou laisse passer
    s.set_style(false, |x| x.color = Color::BLUE);
    s.fill_at(pt(2.5, 3.5), 0.0); // la même zone : sa couleur change, rien ne s'ajoute
    assert_eq!(only(&s), Annotation { style: Style::new(Color::BLUE, 4.0), ..patch });

    s.restart(doc(21, 10, []).turned(false), squares()); // le pot vise l'image telle qu'on la voit
    s.fill_at(pt(5.0, 2.0), 0.0);
    assert_eq!(only(&s).span(), Some((pt(0.0, 0.0), pt(10.0, 10.0))));
    assert_eq!(oriented(&squares(), &s.document().source).pixel(5, 4), 0xFF00_0000);
}

#[test]
fn a_picked_color_is_the_shown_one_never_the_hidden_one() {
    let d = Document { crop: PixelRect::new(2, 2, 10, 8), ..doc(21, 10, [Annotation::redaction(pt(0.0, 0.0), pt(5.0, 5.0), Style::new(Color::NAVY, 4.0))]) };
    assert_eq!([pt(4.9, 4.9), pt(5.0, 5.0), pt(1.0, 5.0), pt(-1e300, f64::MAX)].map(|p| color_at(&d, &squares(), p)), [Some(Color::NAVY), Some(Color::WHITE), None, None]);
}

// ---- Cadre
fn framing() -> Session { let mut s = Session::new(doc(200, 100, [Annotation::arrow(pt(20.0, 20.0), pt(150.0, 80.0), red())]), plain(0, 200, 100), Looks::new(red())); s.set_tool(Tool::Crop); s }
fn frame(s: &mut Session, from: Point, to: Point) -> PixelRect { s.press(from, 4.0, false); s.move_to(to, false, &[]); s.release(); s.frame().unwrap() }

#[test]
fn a_crop_is_undone_and_restored() {
    let exported = |s: &Session| { let i = flatten(s.document(), s.image()); (i.width(), i.height()) };
    let mut s = framing();
    let arrow = only(&s);
    assert_eq!(frame(&mut s, pt(30.0, 10.0), pt(130.4, 70.4)), PixelRect::new(30, 10, 100, 60));
    assert!(exported(&s) == (200, 100) && s.can_undo()); // pas encore validé
    assert_eq!(s.shown().crop, s.document().whole()); // l'image entière reste visible
    s.set_tool(Tool::Select);
    assert!(exported(&s) == (100, 60) && only(&s) == arrow && s.frame().is_none()); // à la même place sur l'image
    assert_eq!(s.shown().crop, PixelRect::new(30, 10, 100, 60));
    s.undo();
    assert!(exported(&s) == (200, 100) && !s.can_undo());
    s.redo();
    assert_eq!(exported(&s), (100, 60));
    s.set_tool(Tool::Crop);
    s.reset_frame();
    assert_eq!(exported(&s), (200, 100));
    s.undo(); // le rétablissement s'annule aussi
    assert_eq!(exported(&s), (100, 60));
}

#[test]
fn a_frame_is_adjusted_by_its_handles_and_moved_from_inside() {
    let mut s = framing();
    assert_eq!(frame(&mut s, pt(0.0, 50.0), pt(40.0, 50.0)), PixelRect::new(40, 0, 160, 100)); // bord gauche de l'image entière
    assert_eq!(frame(&mut s, pt(200.0, 100.0), pt(120.0, 60.0)), PixelRect::new(40, 0, 80, 60)); // coin
    assert_eq!(frame(&mut s, pt(80.0, 20.0), pt(90.0, 25.0)), PixelRect::new(50, 5, 80, 60)); // de l'intérieur
    assert_eq!(frame(&mut s, pt(80.0, 20.0), pt(900.0, 900.0)), PixelRect::new(120, 40, 80, 60)); // arrêté au bord, sans rétrécir
    s.nudge(vec2(-10.0, 0.0));
    assert_eq!(s.frame(), Some(PixelRect::new(110, 40, 80, 60)));
    s.press(pt(10.0, 10.0), 4.0, false); // de l'extérieur : un autre cadre, carré avec Maj
    s.move_to(pt(50.0, 30.0), true, &[]);
    s.release();
    assert_eq!(s.frame(), Some(PixelRect::new(10, 10, 40, 40)));
    assert_eq!(frame(&mut s, pt(60.0, 60.0), pt(60.0, 60.0)), PixelRect::new(10, 10, 40, 40)); // simple clic : rien
    assert_eq!(frame(&mut s, pt(50.0, 50.0), pt(-500.0, 500.0)), PixelRect::new(0, 10, 10, 90)); // au-delà du coin opposé, hors de l'image
    assert_eq!(frame(&mut s, pt(10.0, 55.0), pt(0.0, 55.0)), PixelRect::new(0, 10, 10, 90)); // jamais vide
    s.commit();
    assert_eq!(s.document().crop, PixelRect::new(0, 10, 10, 90));
    s.undo();
    assert!(!s.can_undo()); // tout le réglage : une seule étape

    let mut s = session(Tool::Crop, []); // au clavier
    s.grow(vec2(-100.0, 0.0));
    s.grow(vec2(0.0, -50.0));
    s.nudge(vec2(10.0, 10.0));
    assert_eq!(s.frame(), Some(PixelRect::new(10, 10, 300, 350)));
    s.grow(vec2(-1000.0, 1000.0));
    s.set_tool(Tool::Select);
    assert_eq!(s.document().crop, PixelRect::new(10, 10, 1, 390));
}

#[test]
fn escape_drops_the_gesture_then_the_frame() {
    let mut s = framing();
    frame(&mut s, pt(30.0, 10.0), pt(130.0, 70.0));
    s.press(pt(80.0, 40.0), 4.0, false);
    s.move_to(pt(90.0, 50.0), false, &[]);
    s.cancel();
    assert_eq!(s.frame(), Some(PixelRect::new(30, 10, 100, 60)));
    s.cancel();
    assert_eq!((s.tool(), s.document().crop, s.can_undo()), (Tool::Select, s.document().whole(), false));
}

/// Le C# remettait là le cadre de la fin du réglage précédent, et recadrait au geste suivant.
#[test]
fn escape_in_another_gesture_leaves_the_frame_alone() {
    let mut s = framing();
    frame(&mut s, pt(30.0, 10.0), pt(130.0, 70.0));
    frame(&mut s, pt(80.0, 40.0), pt(90.0, 50.0));
    s.set_tool(Tool::Arrow);
    s.undo();
    s.press(pt(10.0, 90.0), 4.0, false);
    s.move_to(pt(60.0, 90.0), false, &[]);
    s.cancel();
    drag(&mut s, pt(10.0, 90.0), pt(60.0, 90.0));
    assert_eq!((s.document().crop, items(&s).len()), (s.document().whole(), 2));
}

#[test]
fn an_enlarged_frame_stays_readable() {
    let small = Document { crop: PixelRect::new(0, 0, 600, 400), ..doc(1920, 7000, []) };
    let mut s = Session::new(small.clone(), plain(0, 1, 1), Looks::new(red()));
    s.set_finish(Finish { scale: 4.0, ..Finish::NONE });
    let scale = |s: &Session| s.document().finish.as_ref().unwrap().scale;
    assert_eq!(scale(&s), 4.0);
    s.set_tool(Tool::Crop);
    s.reset_frame();
    assert!(s.document().crop == s.document().whole() && (1.0..=3.9).contains(&scale(&s)));
    assert_eq!(json::read(&json::write(s.document()).unwrap()).unwrap().finish, s.document().finish);
    s.undo();
    assert_eq!((s.document().crop, scale(&s)), (small.crop, 4.0));
    let pixels = |d: Document| { let (w, h) = d.size(); w as i64 * h as i64 };
    assert!(pixels(Document { finish: Some(Finish { scale: 4.0, ..Finish::NONE }), ..small }.on(1900, 7000, None)) <= document::MAX_PIXELS); // image reprise, d'une autre taille

    let mut s = session(Tool::Select, []);
    s.set_finish(Finish { color: Color::LIME, ..Finish::NONE }); // rien de visible : rien à garder, aucune étape
    assert!(s.document().finish.is_none() && !s.can_undo());
    for _ in 0..2 { s.set_finish(Finish { border: 5, ..Finish::NONE }); } // le même cadre : une seule étape
    s.undo();
    assert!(!s.can_undo());
}

// ---- Textes et étapes
#[test]
fn typing_is_one_step() {
    let mut s = session(Tool::Text, []);
    click(&mut s, pt(50.0, 100.0));
    assert!(s.typing().is_some() && s.shown().items.is_empty());
    s.set_text("É");
    s.set_text("Éléphant\r\nœuvre");
    s.set_style(false, |x| x.color = Color::BLUE); // pendant la saisie
    s.set_look(look("Arial", 32.0));
    s.commit();
    let note = only(&s);
    assert_eq!((text_of(&note), TextLook::of(&note), note.style.color), ("Éléphant\nœuvre", Some(look("Arial", 32.0)), Color::BLUE));
    let Kind::Text { at, .. } = note.kind else { unreachable!() };
    click(&mut s, at + vec2(5.0, 5.0)); // reprendre le texte, sans rien changer
    assert_eq!(**s.typing().unwrap(), note);
    s.commit();
    s.undo();
    assert!(s.document().items.is_empty() && !s.can_undo());
}

#[test]
fn an_empty_text_leaves_nothing() {
    let mut s = session(Tool::Text, []);
    click(&mut s, pt(50.0, 100.0));
    s.set_text("  \n");
    s.commit();
    assert!(!s.can_undo());
    click(&mut s, pt(50.0, 100.0));
    s.set_text("abc");
    let note = s.selected().unwrap().clone();
    s.start_typing(note); // valide puis rouvre
    s.set_text("");
    s.commit();
    assert!(s.document().items.is_empty());
    s.undo();
    only(&s);
}

#[test]
fn a_bubble_is_dragged_from_its_target_then_typed() {
    let paper = Style::filled(Color::RED, 4.0, Color::WHITE);
    let looks = Looks { bubble: paper.clone(), text: look("Segoe UI", 20.0), ..Looks::new(red()) };
    for (tool, oval) in [(Tool::Bubble, false), (Tool::OvalBubble, true)] {
        let mut s = with(400, tool, looks.clone(), []);
        s.press(pt(50.0, 300.0), REACH, false);
        s.move_to(pt(200.0, 100.0), false, &[]);
        only(&s); // visible pendant le geste
        s.release();
        assert!(s.typing().is_some());
        s.set_text("Ici");
        assert_eq!(text_of(&s.shown().items[0]), "Ici"); // et pendant la frappe
        s.commit();
        assert!(matches!(&only(&s).kind, Kind::Text { text, balloon: Some(b), .. } if text == "Ici" && *b == Balloon { tail: pt(50.0, 300.0), oval }) && only(&s).style == paper);
        s.undo();
        assert!(s.document().items.is_empty() && !s.can_undo()); // geste et texte : une seule étape
    }
    let mut s = with(400, Tool::Bubble, looks, []);
    click(&mut s, pt(200.0, 200.0));
    assert!(matches!(s.typing().unwrap().kind, Kind::Text { balloon: Some(Balloon { tail, .. }), .. } if tail == pt(200.0, 200.0)));
    s.commit();
    assert!(s.document().items.is_empty() && !s.can_undo()); // vide, elle disparaît

    let here = note(100.0, 100.0, "Déjà là", 20.0);
    let mut s = session(Tool::Bubble, [here.clone()]);
    click(&mut s, pt(110.0, 110.0));
    assert_eq!(**s.typing().unwrap(), here);
}

#[test]
fn a_tail_moves_alone_and_its_bubble_moves_whole() {
    let aimed = |x: f64, y: f64, tail: Point| { let mut a = note(x, y, "Ici", 20.0); if let Kind::Text { balloon, .. } = &mut a.kind { *balloon = Some(Balloon { tail, oval: false }); } a };
    let bubble = aimed(100.0, 100.0, pt(50.0, 300.0));
    assert_eq!(bubble.resized(1, pt(60.0, 310.0), false).kind, aimed(100.0, 100.0, pt(60.0, 310.0)).kind);
    assert_eq!(bubble.moved(vec2(10.0, 20.0)).kind, aimed(110.0, 120.0, pt(60.0, 320.0)).kind);
    let larger = bubble.resized(0, handles(&bubble)[0] + vec2(40.0, 30.0), false);
    let (Kind::Text { at, size, balloon, .. }, Kind::Text { at: at2, size: size2, balloon: balloon2, .. }) = (&bubble.kind, &larger.kind) else { panic!() };
    assert!(size2 > size && (at, balloon) == (at2, balloon2));
    assert!(touches(&bubble, pt(60.0, 280.0), 4.0)); // par la pointe aussi
}

#[test]
fn the_look_follows_the_chosen_text() {
    let mut italic = note(100.0, 100.0, "court\nune ligne bien plus longue", 20.0);
    if let Kind::Text { italic, .. } = &mut italic.kind { *italic = true; }
    let mut s = session(Tool::Select, [italic.clone()]);
    s.select_next(1);
    let start = s.looks().text.clone();
    assert!(start.italic && !start.bold);
    for align in [TextAlign::Left, TextAlign::Center, TextAlign::Right] { // le texte aligné garde son cadre, sans nouveau retour à la ligne
        s.set_look(TextLook { align, ..start.clone() });
        assert_eq!((TextLook::of(&only(&s)), box_of(&only(&s))), (Some(TextLook { align, ..start.clone() }), box_of(&italic)));
    }
}

#[test]
fn deleting_the_second_step_renumbers_the_third() {
    let mut s = session(Tool::Step, []);
    for x in [50.0, 150.0, 250.0] { click(&mut s, pt(x, 50.0)); }
    let numbers = |s: &Session| items(s).iter().map(|a| s.document().number_of(a.id)).collect::<Vec<_>>();
    assert_eq!(numbers(&s), [1, 2, 3]);
    let third = chosen(&s).id;
    click(&mut s, pt(150.0, 50.0)); // avec l'outil étape, cliquer sur une étape la choisit
    s.delete();
    assert!(numbers(&s) == [1, 2] && s.document().number_of(third) == 2);
    s.undo();
    assert_eq!(s.document().number_of(third), 3);
}

#[test]
fn a_step_goes_on_top_of_a_chosen_shape() {
    let mut s = session(Tool::Rectangle, []);
    s.set_style(false, |x| x.fill = Some(Color::BLUE));
    drag(&mut s, pt(10.0, 10.0), pt(200.0, 200.0));
    s.set_tool(Tool::Step);
    click(&mut s, pt(100.0, 100.0));
    assert!(chosen(&s).is_step());
    s.undo();
    only(&s); // une seule étape d'annulation
}

#[test]
fn a_step_and_a_text_resize_from_their_handle() {
    let size = |a: &Annotation| match a.kind { Kind::Step { size, .. } | Kind::Text { size, .. } => size, _ => panic!() };
    let (step, text) = (Annotation::step(pt(100.0, 100.0), 40.0, red()), note(10.0, 10.0, "abc", 20.0));
    assert_eq!([pt(140.0, 100.0), pt(100.0, 100.0)].map(|p| size(&step.resized(0, p, false))), [80.0, 16.0]);
    let corner = handles(&text)[0] - pt(10.0, 10.0);
    assert_eq!([pt(10.0, 10.0) + corner * 2.0, pt(-50.0, -50.0)].map(|p| size(&text.resized(0, p, false))), [40.0, 8.0]);
}

#[test]
fn a_number_is_readable_on_any_color() {
    let light = |c: Color| { let l = |v: u8| if v <= 10 { v as f64 / 255.0 / 12.92 } else { ((v as f64 / 255.0 + 0.055) / 1.055).powf(2.4) }; 0.2126 * l(c.r) + 0.7152 * l(c.g) + 0.0722 * l(c.b) + 0.05 };
    for i in 0..4096u32 {
        let back = Color::rgb((i >> 8) as u8 * 17, (i >> 4 & 15) as u8 * 17, (i & 15) as u8 * 17);
        let (a, b) = (light(back), light(readable(back)));
        assert!(a.max(b) / a.min(b) >= 4.5, "{back:?}");
    }
}

// ---- Masques, effets, tampons, loupe, bande
#[test]
fn a_mask_and_an_effect_keep_their_own_settings() {
    let ink = Style::new(Color::BLACK, 4.0);
    let mut s = with(120, Tool::Arrow, Looks { mask: ink.clone(), effect: EffectLook { kind: EffectKind::Pixelate, strength: 8.0 }, ..Looks::new(red()) }, []);
    let draw = |s: &mut Session, x: f64| { s.press(pt(x, 5.0), 2.0, false); s.move_to(pt(x + 20.0, 30.0), false, &[]); s.release(); };
    draw(&mut s, 5.0);
    s.set_tool(Tool::Redact);
    draw(&mut s, 30.0);
    s.press(pt(5.0, 5.0), 2.0, false); // choisit la flèche sans changer d'outil
    s.release();
    draw(&mut s, 60.0); // le masque suivant garde quand même sa couleur
    assert_eq!(items(&s).into_iter().map(|a| a.style).collect::<Vec<_>>(), [red(), ink.clone(), ink]);
    s.set_tool(Tool::Effect);
    draw(&mut s, 90.0);
    s.set_effect(EffectLook { kind: EffectKind::Blur, strength: 16.0 });
    assert!(matches!(items(&s)[3].kind, Kind::Effect { effect: EffectKind::Blur, strength: 16.0, .. }));
    s.undo();
    assert_eq!(s.looks().effect, EffectLook { kind: EffectKind::Pixelate, strength: 8.0 });
    s.set_tool(Tool::Rectangle);
    assert_eq!(*s.style(), red());
}

#[test]
fn zones_are_masked_in_one_step() {
    let ink = Style::new(Color::BLACK, 0.0);
    let mut s = Session::new(doc(200, 40, []), plain(0xFFFF_FFFF, 200, 40), Looks { mask: ink, ..Looks::new(red()) });
    s.mask([]);
    assert!(!s.can_undo());
    s.mask([Rect::new(10.0, 5.0, 50.0, 20.0), Rect::new(100.0, 5.0, 20.0, 20.0)]);
    assert!(s.selection().len() == 2 && s.document().items.iter().all(|a| hides(a)));
    let flat = flatten(s.document(), s.image());
    assert_eq!([30, 80, 110].map(|x| flat.pixel(x, 15)), [0xFF00_0000, 0xFFFF_FFFF, 0xFF00_0000]);
    s.undo();
    assert!(s.document().items.is_empty() && !s.can_undo());
}

#[test]
fn every_stamp_is_placed_by_a_click_and_keeps_its_proportions() {
    for kind in StampKind::ALL {
        let mut s = session(Tool::Stamp, []);
        s.set_stamp(*kind);
        click(&mut s, pt(100.0, 100.0));
        let stamp = chosen(&s);
        assert!(matches!(stamp.kind, Kind::Stamp { stamp, .. } if stamp == *kind) && stamp.span() == Some((pt(76.0, 76.0), pt(124.0, 124.0))) && s.can_undo());
        let large = stamp.resized(7, pt(180.0, 130.0), false);
        let size = to(&large) - from(&large);
        assert_eq!(size.x, size.y);
        assert!(flatten(s.document(), s.image()).pixels().contains(&stamp.style.color.to_u32()), "{kind:?}");
    }
}

#[test]
fn a_lens_is_drawn_over_what_it_enlarges_and_moves_without_it() {
    let mut s = session(Tool::Lens, []);
    s.set_zoom(3.0);
    s.press(pt(80.0, 80.0), 4.0, false);
    s.move_to(pt(120.0, 118.0), false, &[]);
    s.release();
    let seen = |s: &Session| { let Kind::Lens { from, to, focus, zoom } = chosen(s).kind else { panic!() }; (focus, from, to, zoom) };
    assert_eq!(seen(&s), (pt(100.0, 100.0), pt(40.0, 40.0), pt(160.0, 160.0), 3.0));
    s.press(pt(100.0, 100.0), 4.0, false); // prise par le milieu, elle se déplace ; ce qu'elle montre reste
    s.move_to(pt(100.0, 130.0), false, &[]);
    s.release();
    assert_eq!(seen(&s), (pt(100.0, 100.0), pt(40.0, 70.0), pt(160.0, 190.0), 3.0));
}

#[test]
fn a_band_is_taken_out_across_the_gesture() {
    let mut s = session(Tool::Strip, [rect(10.0, 10.0, 40.0, 30.0), rect(100.0, 35.0, 40.0, 10.0), Annotation::redaction(pt(10.0, 45.0), pt(20.0, 60.0), red())]);
    s.press(pt(50.0, 30.0), 4.0, false);
    s.move_to(pt(52.0, 50.0), false, &[]); // plutôt vertical : des lignes
    assert_eq!(s.marquee(), Some(Rect::new(0.0, 30.0, 400.0, 20.0)));
    s.release();
    assert_eq!(items(&s).iter().map(|a| (from(a).y, to(a).y)).collect::<Vec<_>>(), [(10.0, 30.0), (30.0, 40.0)]); // le masque couvre toujours ce qu'il reste du secret
    assert_eq!((s.document().source.height, s.document().crop.height, s.marquee()), (380, 380, None));
    drag(&mut s, pt(50.0, 30.0), pt(80.0, 35.0));
    assert_eq!((s.document().crop.width, s.document().crop.height), (370, 380));
    s.undo();
    s.undo();
    assert!(items(&s).len() == 3 && s.document().source.cuts.is_none() && !s.can_undo());
}

// ---- Sans souris
#[test]
fn everything_is_placed_moved_and_grown_by_keyboard() {
    for tool in [Tool::Arrow, Tool::Line, Tool::Rectangle, Tool::Ellipse, Tool::Step, Tool::Pen, Tool::Highlighter, Tool::Redact, Tool::Effect, Tool::Lens, Tool::Stamp] {
        let mut s = session(tool, []);
        s.place(pt(200.0, 150.0), 100.0);
        let seen = |s: &Session| outline_bounds(&only(s));
        let placed = seen(&s);
        assert!(s.selected().is_some() && Rect::new(0.0, 0.0, 400.0, 400.0).contains_rect(placed) && placed.contains(pt(200.0, 150.0)), "{tool:?} {placed:?}");
        s.nudge(vec2(10.0, 0.0));
        s.nudge(vec2(10.0, 0.0));
        s.commit();
        assert!((seen(&s).x - placed.x - 20.0).abs() < 1e-3);
        let before = seen(&s).width;
        s.grow(vec2(10.0, 0.0));
        s.commit();
        assert!(seen(&s).width > before, "{tool:?}");
        s.undo();
        s.undo();
        assert_eq!(seen(&s), placed);
        s.undo();
        assert!(s.document().items.is_empty());
    }
    let mut s = session(Tool::Text, []);
    s.place(pt(900.0, 150.0), 100.0); // hors de l'image : ramené au bord
    s.set_text("ici");
    s.commit();
    assert!(matches!(only(&s).kind, Kind::Text { at, .. } if at == pt(400.0, 150.0)));
    s.grow(vec2(1.0, 0.0));
    s.commit();
    assert_eq!(TextLook::of(&only(&s)).unwrap().size, 25.0);
}

#[test]
fn a_held_arrow_key_is_one_step() {
    let line = line(0.0, 50.0, 100.0, 50.0);
    let mut s = session(Tool::Select, [line.clone()]);
    click(&mut s, pt(50.0, 50.0));
    for _ in 0..5 { s.nudge(vec2(1.0, 0.0)); }
    s.commit();
    s.nudge(vec2(0.0, 10.0)); // pas encore terminé quand on annule
    s.undo();
    assert_eq!(chosen(&s), spanning(&line, pt(5.0, 50.0), pt(105.0, 50.0)));
    s.undo();
    assert_eq!(chosen(&s), line);
}

#[test]
fn annotations_are_walked_through_by_keyboard() {
    let mut s = session(Tool::Select, []);
    s.select_next(1); // document vide
    assert!(s.selected().is_none());
    s.set_tool(Tool::Arrow);
    s.place(pt(50.0, 50.0), 40.0);
    s.set_tool(Tool::Step);
    s.place(pt(200.0, 50.0), 40.0);
    s.cancel();
    for (by, step) in [(1, false), (1, true), (1, false), (-1, true)] { s.select_next(by); assert_eq!(chosen(&s).is_step(), step); }
    assert!(s.tool() == Tool::Select && s.style_use() == StyleUse::Common);
}
