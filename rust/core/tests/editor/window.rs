//! Ce que la fenêtre décide : place de l'image, groupes repliés, réglages offerts.
use super::*;
use crow_core::{document::Cut, editor::{FOLDED, MAX_ZOOM, MIN_ZOOM, Offers, Scene, View, can_purge, fold, hides_otherwise, kind_of, name_of, offered, told, usable_scale}, geom::vec2, sensitive::SensitiveKind};

#[test]
fn groups_fold_in_order_only_as_needed() {
    let groups = [(57.0, 1), (165.0, 6), (93.0, 3), (267.0, 5), (133.0, 4), (55.0, 2)]; // 770 en tout
    for (width, expected) in [(770.0, ""), (f64::INFINITY, ""), (765.0, "2"), (720.0, "2,4"), (624.0, "2,3,4"), (100.0, "1,2,3,4")] {
        let folded = fold(&groups, width);
        let which: Vec<String> = folded.iter().enumerate().filter(|f| *f.1).map(|f| f.0.to_string()).collect();
        assert_eq!(which.join(","), expected);
        if width >= 480.0 { assert!(groups.iter().zip(folded).map(|(g, f)| if f { FOLDED } else { g.0 }).sum::<f64>() <= width); }
    }
}

#[test]
fn zoom_and_pan() {
    let mut v = View::default();
    v.show(&doc(1600, 600, []), (400, 300));
    assert_eq!(v.zoom(), 0.25); // ajusté à la largeur
    assert_eq!(v.to_image(pt(0.0, 75.0)), pt(0.0, 0.0)); // centré en hauteur

    let at = pt(100.0, 140.0);
    v.set_zoom(0.6, at); // plus grande que la surface : elle n'est plus centrée
    let under = v.to_image(at);
    for _ in 0..3 { v.set_zoom(v.zoom() * 1.25, at); }
    assert!((v.to_image(at) - under).length() < 3.0); // à l'arrondi au pixel près
    v.set_zoom(1.004, at);
    assert_eq!(v.zoom(), 1.0);
    v.set_zoom(100.0, at);
    assert_eq!(v.zoom(), MAX_ZOOM);

    v.pan(vec2(1e6, 1e6)); // l'image ne quitte pas la surface
    assert_eq!(v.to_image(pt(0.0, 0.0)), pt(0.0, 0.0));
    v.pan(vec2(-1e6, -1e6));
    assert_eq!(v.to_image(pt(400.0, 300.0)), pt(1600.0, 600.0));
    v.set_zoom(0.0, at);
    assert_eq!(v.zoom(), MIN_ZOOM);
    v.fit();
    assert_eq!(v.zoom(), 0.25);
}

#[test]
fn the_image_stays_in_place_when_its_frame_changes() {
    let mut v = View::default();
    let whole = doc(1600, 1200, []);
    v.show(&whole, (400, 300));
    v.set_zoom(1.0, pt(0.0, 0.0));
    v.pan(vec2(-500.0, -400.0));
    let at = v.from_image(pt(700.0, 600.0));
    v.show(&Document { crop: PixelRect::new(300, 200, 1000, 800), ..whole.clone() }, (400, 300));
    assert_eq!(v.from_image(pt(700.0, 600.0)), at);
    v.show(&Document { finish: Some(Finish { border: 16, ..Finish::NONE }), ..whole }, (400, 300));
    assert_eq!(v.from_image(pt(700.0, 600.0)), at);
}

#[test]
fn settings_follow_the_tool_then_the_chosen_annotation() {
    let of = |tool| Offers::of(&session(tool, []));
    let arrow = of(Tool::Arrow);
    assert!(arrow.thickness() && arrow.dash() && arrow.shadow() && arrow.opacity() && arrow.colors && !arrow.fill);
    assert!(of(Tool::Rectangle).fill);
    let text = of(Tool::Text);
    assert!(text.text && text.fill && !text.thickness() && text.header() == strings::TOOL_TEXT);
    assert!(of(Tool::Bubble).color_name() == strings::EDITOR_COLOR, "celle d'une bulle est aussi celle de son texte");
    assert!(!of(Tool::Redact).opacity(), "un masque est toujours opaque");
    assert!(!of(Tool::Highlighter).opacity() && of(Tool::Highlighter).thickness());
    assert!(!of(Tool::Effect).colors && !of(Tool::Crop).colors && !of(Tool::Eraser).colors && of(Tool::Fill).opacity());

    let mut s = session(Tool::Arrow, [Annotation::redaction(pt(10.0, 10.0), pt(50.0, 50.0), red())]);
    s.select_all();
    assert_eq!(Offers::of(&s).kind, Tool::Redact);
}

#[test]
fn every_annotation_has_a_short_name() {
    let d = doc(400, 400, [Annotation::step(pt(9.0, 9.0), 20.0, red()), Annotation::step(pt(40.0, 40.0), 20.0, red()), Annotation::text(pt(0.0, 0.0), " une\nligne ", "Segoe UI", 20.0, red()), Annotation::text(pt(0.0, 0.0), &"a".repeat(50), "Segoe UI", 20.0, red()), Annotation::redaction(pt(0.0, 0.0), pt(9.0, 9.0), red()), line(0.0, 0.0, 9.0, 9.0)]);
    let names: Vec<String> = d.items.iter().map(|a| name_of(&d, a)).collect();
    assert_eq!(names[1], format!("{} 2", strings::TOOL_STEP));
    assert_eq!(names[2], "une ligne");
    assert_eq!(names[3], "a".repeat(40) + "…");
    assert_eq!(names[4], "Masque opaque", "sans la mise en garde");
    assert_eq!(kind_of(&d.items[5]), Tool::Line);
}

#[test]
fn a_mask_or_a_new_frame_makes_the_known_text_wrong() {
    let plain = doc(400, 400, [line(0.0, 0.0, 9.0, 9.0)]);
    let masked = doc(400, 400, [Annotation::redaction(pt(0.0, 0.0), pt(9.0, 9.0), red())]);
    assert!(!can_purge(&plain) && can_purge(&masked));
    assert!(!hides_otherwise(&doc(400, 400, []), &plain));
    assert!(hides_otherwise(&plain, &masked));
    let cropped = Document { crop: PixelRect::new(0, 0, 200, 200), ..plain.clone() };
    assert!(can_purge(&cropped) && hides_otherwise(&plain, &cropped));
    assert!(can_purge(&Document { source: ImageRef { cuts: Some(vec![Cut { rows: true, at: 3, size: 4 }]), ..plain.source.clone() }, ..plain }));
}

#[test]
fn lists_offer_an_unusual_value_in_its_place() {
    assert_eq!(offered(&[2.0, 4.0, 8.0], 4.0), (vec![2.0, 4.0, 8.0], 1));
    assert_eq!(offered(&[2.0, 4.0, 8.0], 5.5), (vec![2.0, 4.0, 5.5, 8.0], 2));
}

#[test]
fn the_output_never_grows_past_what_memory_holds() {
    assert_eq!(usable_scale(PixelRect::new(0, 0, 100, 100), 9.0), Finish::MAX_SCALE);
    assert_eq!(usable_scale(PixelRect::new(0, 0, 20_000, 10_000), 3.0), 1.0, "à sa taille, toujours");
    assert_eq!(usable_scale(PixelRect::new(0, 0, 100, 100), 0.0), Finish::MIN_SCALE);
}

#[test]
fn found_data_is_told_by_kind() {
    use SensitiveKind::*;
    assert_eq!(told(&[Phone, Email, Phone]), format!("{} (1), {} (2)", strings::SENSITIVE_EMAIL, strings::SENSITIVE_PHONE));
}

/// Ce que montre une surface de cette taille, en ARGB.
fn seen(s: &Session, v: &View) -> Vec<u32> {
    let (shown, mut bytes) = (s.shown(), vec![0; (v.size().x * v.size().y) as usize * 4]);
    Scene::of(s, &shown, v, 1.0, Color::rgb(1, 2, 3)).paint(&mut bytes);
    bytes.as_chunks::<4>().0.iter().map(|p| u32::from_be_bytes([p[3], p[0], p[1], p[2]])).collect()
}

#[test]
fn the_editor_at_100_percent_shows_the_exported_pixels() {
    for items in [vec![], vec![Annotation::arrow(pt(20.0, 20.0), pt(200.0, 150.0), red()), rect(60.0, 40.0, 120.0, 80.0), Annotation::text(pt(40.0, 90.0), "Vérifier", "Segoe UI", 24.0, red())]] {
        let most = if items.is_empty() { 0 } else { 32 }; // Skia lisse un bord un peu autrement selon la taille de la toile
        let d = Document { crop: PixelRect::new(11, 7, 300, 180), ..doc(320, 200, items) };
        let (mut v, s) = (View::default(), Session::new(d.clone(), photo(320, 200), Looks::new(red())));
        v.show(&d, (300, 180));
        assert_eq!(v.zoom(), 1.0);
        let gap = seen(&s, &v).iter().zip(render::flatten(&d, &photo(320, 200)).pixels()).flat_map(|(a, b)| a.to_be_bytes().into_iter().zip(b.to_be_bytes())).map(|(a, b)| a.abs_diff(b)).max();
        assert!(gap <= Some(most), "{gap:?}");
    }
}

#[test]
fn outside_the_frame_being_set_the_image_is_darker() {
    let mut s = session(Tool::Crop, []);
    drag(&mut s, pt(100.0, 100.0), pt(300.0, 300.0));
    let mut v = View::default();
    v.show(&s.shown(), (400, 400));
    let all = seen(&s, &v);
    assert_eq!((all[200 * 400 + 200], all[20 * 400 + 200]), (0xFFFF_FFFF, 0xFF66_6666));
}
