mod common;
use common::*;
use crow_core::{document::Finish, editing::*, geom::{pt, vec2}, patch::Mask, render::*, *};

fn pixels(b: &Bitmap) -> Vec<u32> { b.pixels() }

#[test]
fn hidden_is_neither_drawn_nor_reached_and_locked_is_only_drawn() {
    let (photo, mask) = (photo(50, 50), Annotation::redaction(pt(10.0, 10.0), pt(30.0, 30.0), red()));
    assert_eq!(flatten(&doc(50, 50, [Annotation { hidden: true, ..mask.clone() }]), &photo), photo);
    assert_eq!(flatten(&doc(50, 50, [mask.clone()]), &photo), flatten(&doc(50, 50, [Annotation { locked: true, ..mask.clone() }]), &photo));
    assert!(hit(&doc(50, 50, [Annotation { locked: true, ..mask.clone() }]), pt(20.0, 20.0), 4.0).is_none() && hit(&doc(50, 50, [mask]), pt(20.0, 20.0), 4.0).is_some());
}

/// Chaque pixel touché est couvert, aucun autre ne change, quel que soit le cadre demandé.
#[test]
fn a_mask_covers_exactly_the_pixels_it_touches() {
    let photo = photo(60, 50);
    for (from, to) in [(pt(10.0, 10.0), pt(30.0, 20.0)), (pt(10.4, 10.6), pt(29.2, 19.1)), (pt(40.0, 45.0), pt(1e9, 1e9)), (pt(30.0, 20.0), pt(-5.0, -1e300)), (pt(20.2, 20.2), pt(20.3, 20.3))] {
        for color in [Color::argb(1, 9, 8, 7), Color::BLACK] { // un masque transparent masque quand même
            let a = Annotation::redaction(from, to, Style::new(color, 0.0));
            let (r, flat) = (pixel_box(&a), flatten(&doc(60, 50, [a]), &photo));
            for y in 0..50 { for x in 0..60 {
                let inside = (x as f64) >= r.left() && (x as f64) < r.right() && (y as f64) >= r.top() && (y as f64) < r.bottom();
                assert_eq!(flat.pixel(x, y), if inside { opaque(color).to_u32() } else { photo.pixel(x, y) }, "{x},{y} {from:?} {to:?}");
            } }
        }
    }
}

/// Rien ne passe au-dessus d'un masque, et aucun effet n'étale ce qu'il cache.
#[test]
fn nothing_shows_what_a_mask_hides() {
    let mut p = vec![0xFF00_00FFu32; 300 * 200]; // bleu, et un secret rouge
    for y in 40..60 { for x in 40..60 { p[y * 300 + x] = 0xFFFF_0000; } }
    let secret = Bitmap::from_pixels(&p, 300);
    let black = Style::new(Color::BLACK, 2.0);
    let mask = Annotation::redaction(pt(40.0, 40.0), pt(60.0, 60.0), black.clone());
    let red_wins = |b: &Bitmap| b.pixels().iter().any(|p| p >> 16 & 255 > p & 255); // blanc, bleu et noir ont autant de bleu que de rouge, ou plus
    for zoom in [1.5, 2.0, 6.0] {
        assert!(!red_wins(&flatten(&doc(300, 200, [mask.clone(), Annotation::new(Kind::Lens { from: pt(150.0, 50.0), to: pt(250.0, 150.0), focus: pt(52.3, 47.7), zoom }, black.clone())]), &secret)), "{zoom}");
    }
    for effect in [EffectKind::Blur, EffectKind::Pixelate] {
        let d = doc(300, 200, [Annotation::effect(effect, pt(10.0, 10.0), pt(150.0, 120.0), 24.0, black.clone()), mask.clone()]);
        let red = |d: &Document| flatten(d, &secret).pixels().iter().any(|p| p >> 16 & 255 > 0); // ni l'image ni le masque n'en ont
        assert!(!red(&d) && red(&Document { items: vec![d.items[0].clone()], ..d.clone() }));
        assert_eq!(flatten(&d, &secret).pixel(200, 150), 0xFF00_00FF);
    }
    assert_eq!(color_at(&doc(300, 200, [mask.clone()]), &secret, pt(50.0, 50.0)), Some(Color::BLACK));
    assert_eq!(color_at(&doc(300, 200, [mask]), &secret, pt(-1.0, 50.0)), None);
}

#[test]
fn a_lens_enlarges_what_it_frames_and_follows_a_new_image() {
    let mut p = vec![0xFFFF_FFFFu32; 200 * 200];
    for y in 90..110 { for x in 90..110 { p[y * 200 + x] = 0xFF00_00FF; } }
    let d = doc(200, 200, [Annotation::lens_over(pt(80.0, 80.0), pt(120.0, 118.0), 3.0, red())]);
    assert_eq!(d.items[0].span(), Some((pt(40.0, 40.0), pt(160.0, 160.0))));
    let flat = flatten(&d, &Bitmap::from_pixels(&p, 200));
    assert_eq!((flat.pixel(75, 75), flat.pixel(66, 66)), (0xFF00_00FF, 0xFFFF_FFFF)); // le carré bleu fait 60 pixels
    let away = doc(100, 100, [Annotation::new(Kind::Lens { from: pt(50.0, 50.0), to: pt(90.0, 90.0), focus: pt(20.0, 20.0), zoom: 2.0 }, Style::new(Color::BLACK, 2.0))]);
    assert!(pixels(&flatten(&away, &plain(0xFFFF_0000, 100, 100))).contains(&0xFFFF_0000));
    assert!(!pixels(&flatten(&away, &plain(0xFF00_00FF, 100, 100))).iter().any(|p| p >> 16 & 255 > p & 255)); // plus rien de l'ancienne, rouge
}

#[test]
fn a_spotlight_darkens_the_rest() {
    let spot = |x: f64| Annotation::effect(EffectKind::Spotlight, pt(x, 20.0), pt(x + 30.0, 60.0), 60.0, red());
    let flat = flatten(&doc(100, 100, [spot(10.0), spot(30.0)]), &plain(0xFFFF_FFFF, 100, 100));
    assert_eq!([5, 20, 35, 50, 80].map(|x| flat.pixel(x, 40)), [0xFF66_6666, 0xFFFF_FFFF, 0xFFFF_FFFF, 0xFFFF_FFFF, 0xFF66_6666]); // deux qui se chevauchent n'en font qu'un
}

#[test]
fn a_band_taken_out_closes_the_gap() {
    let photo = photo(50, 40);
    for rows in [true, false] {
        let d = doc(50, 40, []).without(rows, 10, 15);
        assert_eq!((d.source.width, d.source.height), if rows { (50, 25) } else { (35, 40) });
        let flat = flatten(&d, &photo);
        for y in 0..flat.height() { for x in 0..flat.width() { assert_eq!(flat.pixel(x, y), photo.pixel(if rows || x < 10 { x } else { x + 15 }, if !rows || y < 10 { y } else { y + 15 })); } }
        for flip in [true, false] { // puis tournée : l'image entière suit
            let d = d.without(!rows, 3, 4);
            assert_eq!(turned(&flatten(&d, &photo), if flip { 0 } else { 1 }, flip), flatten(&d.turned(flip), &photo));
        }
    }
}

#[test]
fn four_quarter_turns_or_two_flips_change_nothing() {
    let photo = photo(50, 40);
    let d = doc(50, 40, [rect(3.0, 4.0, 20.0, 10.0), Annotation::stroke(false, &[pt(1.0, 1.0), pt(9.0, 30.0), pt(20.0, 2.0)], red()), Annotation { angle: 20.0, ..rect(20.0, 20.0, 9.0, 5.0) }]);
    let (four, two) = ((0..4).fold(d.clone(), |d, _| d.turned(false)), d.turned(true).turned(true));
    for back in [four, two] { assert_eq!((back.source.clone(), back.crop), (d.source.clone(), d.crop)); assert_eq!(flatten(&back, &photo), flatten(&d, &photo)); }
}

#[test]
fn what_is_drawn_follows_a_band_taken_out() {
    let half: Vec<u32> = (0..1000).map(|i| if i / 10 < 50 { 0xFFFF_FFFF } else { 0xFF00_0000 }).collect();
    let patch = Annotation::new(Kind::Patch { from: pt(0.0, 0.0), to: pt(10.0, 100.0), png: Png::new(export::png(&Bitmap::from_pixels(&half, 10))) }, red());
    let d = doc(400, 300, [rect(10.0, 10.0, 40.0, 30.0), rect(100.0, 35.0, 40.0, 10.0), rect(200.0, 20.0, 40.0, 60.0), rect(300.0, 100.0, 40.0, 30.0), Annotation::step(pt(350.0, 110.0), 20.0, red()), patch, Annotation::redaction(pt(10.0, 45.0), pt(20.0, 60.0), red())]).without(true, 30, 20);
    assert_eq!(d.items.len(), 6); // la deuxième était toute dans la bande
    let y = |i: usize| { let (from, to) = d.items[i].span().unwrap(); (from.y, to.y) };
    assert_eq!([y(0), y(1), y(2), y(5)], [(10.0, 30.0), (20.0, 60.0), (80.0, 110.0), (30.0, 40.0)]); // le masque couvre toujours ce qu'il reste du secret
    assert!(matches!(d.items[3].kind, Kind::Step { at, .. } if at == pt(350.0, 90.0)));
    let Kind::Patch { png, .. } = &d.items[4].kind else { panic!() };
    assert_eq!((Mask::of(png, 400, 300).unwrap().height, touches(&d.items[4], pt(5.0, 29.0), 0.0), touches(&d.items[4], pt(5.0, 31.0), 0.0)), (80, true, false));
    assert_eq!((d.source.width, d.crop.height), (400, 280));
}

#[test]
fn frame_shadow_and_size_surround_the_image() {
    let photo = photo(50, 40);
    let with = |border, shadow, scale| finished(&Document { finish: Some(Finish { border, color: Color::LIME, shadow, scale }), ..doc(50, 40, []) }, &photo);
    let framed = with(5, false, 1.0);
    assert_eq!((framed.width(), framed.height(), framed.pixel(0, 0), framed.pixel(4, 4), framed.pixel(5, 5)), (60, 50, 0xFF00_FF00, 0xFF00_FF00, photo.pixel(0, 0)));
    let shaded = with(0, true, 1.0);
    assert!(shaded.pixel(0, 0) >> 24 < 20 && shaded.pixel(shaded.width() / 2, shaded.height() - 22) >> 24 > 60); // transparente au loin, sombre au bord
    assert_eq!((with(0, false, 0.5).width(), with(0, false, 0.5).height()), (25, 20));
}

#[test]
fn text_has_a_size_an_ink_and_its_fallbacks() {
    let note = |text: &str| Annotation::text(pt(10.0, 10.0), text, "Segoe UI", 24.0, red());
    let (one, two) = (box_of(&note("Éléphant")), box_of(&note("Éléphant\nœuvre")));
    assert!(one.width > 90.0 && one.width < 130.0 && (one.height - (24.0 * 1.3301 + 12.0)).abs() < 0.1, "{one:?}"); // l'interligne de Segoe UI
    assert!((two.height - one.height - 24.0 * 1.3301).abs() < 0.1);
    assert!(box_of(&note("a  ")).width > box_of(&note("a")).width + 5.0);
    for text in ["漢字", "😀 ok", "مرحبا", "e\u{301}"] {
        // Un Linux sans police pour cette écriture ne peut rien en dessiner.
        if cfg!(not(windows)) && skia_safe::FontMgr::new().match_family_style_character("", skia_safe::FontStyle::normal(), &[], text.chars().next().unwrap() as i32).is_none() { continue; }
        assert!(!outline_bounds(&note(text)).is_empty() && flatten(&doc(200, 60, [note(text)]), &plain(0xFFFF_FFFF, 200, 60)).pixels().iter().filter(|p| **p == 0xFFFF_0000).count() > 20, "{text}");
    }
    let odd = Annotation::text(pt(10.0, 10.0), "a", "\\\\serveur\\police\0", 24.0, red()); // un nom de police venu d'ailleurs
    assert_eq!(box_of(&odd).height, one.height);
}

#[test]
fn handles_resize_turn_and_snap() {
    let a = rect(10.0, 10.0, 40.0, 20.0);
    assert_eq!((handles(&a).len(), handles(&a)[7]), (8, pt(50.0, 30.0)));
    assert_eq!(a.resized(7, pt(70.0, 40.0), true).span(), Some((pt(10.0, 10.0), pt(70.0, 70.0))));
    assert_eq!(a.resized(0, pt(0.0, 5.0), false).span(), Some((pt(0.0, 5.0), pt(50.0, 30.0))));
    let tilted = a.turned_to(390.0);
    assert!((tilted.angle - 30.0).abs() < 1e-9);
    let corner = handles(&tilted)[0];
    assert!((handles(&tilted.resized(7, pt(90.0, 90.0), false))[0] - corner).length() < 1e-9); // le côté opposé ne bouge pas à l'écran
    assert_eq!(snap(pt(0.0, 0.0), pt(10.0, 1.0)), pt(10.0, 0.0));
    let line = Annotation::stroke(false, &[pt(0.0, 0.0), pt(100.0, 0.0)], red());
    let parts = line.erased(pt(50.0, 0.0), 8.0).unwrap();
    assert!(parts.len() == 2 && parts[0].id == line.id && line.erased(pt(50.0, 40.0), 8.0).is_none());
    assert_eq!(parts[0].kind, Kind::Stroke { highlighter: false, points: [pt(0.0, 0.0), pt(40.0, 0.0)].into() });
    assert_eq!(simplify(&[pt(0.0, 0.0), pt(1.0, 0.01), pt(2.0, 0.0), pt(2.0, 5.0)], 0.5), [pt(0.0, 0.0), pt(2.0, 0.0), pt(2.0, 5.0)]);
    assert_eq!(a.moved(vec2(1.0, 2.0)).span(), Some((pt(11.0, 12.0), pt(51.0, 32.0))));
}

#[test]
fn a_new_image_keeps_what_fits() {
    let d = Document { crop: PixelRect::new(5, 5, 50, 50), ..doc(200, 100, [rect(150.0, 60.0, 30.0, 30.0), rect(10.0, 10.0, 20.0, 20.0)]) };
    assert_eq!((d.on(200, 100, None).crop, d.on(200, 100, None).items), (d.crop, d.items.clone()));
    let small = d.on(100, 50, None);
    assert_eq!((small.crop, small.items[1].clone()), (PixelRect::new(0, 0, 100, 50), d.items[1].clone()));
    let r = outline_bounds(&small.items[0]);
    assert!(r.right() <= 100.0 && r.bottom() <= 50.0, "{r:?}");
}
