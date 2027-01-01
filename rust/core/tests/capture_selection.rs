//! Sélecteur, conversion HDR, texte lu et étapes (SelectionTests, SelectorTests, CaptureTests, ScreenTextTests, AutomationTests : parties sans fenêtre ni écran).
use crow_core::{geom::pt, hdr::HdrToSdr, screen_text, selection::{self as sel, *}, shots::TextWord, step_recorder::StepRecorder, *};
use std::{sync::{Arc, Mutex}, time::Duration};

// Écran de gauche plus bas que le principal : le bureau n'est pas un rectangle.
const LEFT: PixelRect = PixelRect::new(-2560, 200, 2560, 1000);
const MAIN: PixelRect = PixelRect::new(0, 0, 3440, 1440);
const WINDOW: PixelRect = PixelRect::new(50, 60, 800, 600);

fn at(x: i32, y: i32) -> SelectionCursor { SelectionCursor::new(vec![LEFT, MAIN], (x, y), |p| if WINDOW.contains(p.0, p.1) { WINDOW } else { MAIN }) }

#[test]
fn rectangles_handle_negative_coordinates() {
    let left = PixelRect::new(-2560, 0, 2560, 1440);
    assert!(left.contains(-2560, 0));
    assert!(!left.contains(0, 0)); // premier pixel de l'écran suivant
    assert_eq!(left.union(MAIN), PixelRect::new(-2560, 0, 6000, 1440));
    assert_eq!(left.intersect(PixelRect::new(-10, 5, 30, 20)), PixelRect::new(-10, 5, 10, 20));
    assert!(left.intersect(MAIN).is_empty());
    assert_eq!(PixelRect::default().union(MAIN), MAIN);
    assert_eq!(PixelRect::from_edges(-5, -7, 3, 2), PixelRect::new(-5, -7, 8, 9));
}

#[test]
fn both_corner_pixels_are_included() {
    assert_eq!(sel::between((-200, 300), (199, 499)), PixelRect::new(-200, 300, 400, 200)); // à cheval sur l'écran de gauche
    assert_eq!(sel::between((199, 499), (-200, 300)), PixelRect::new(-200, 300, 400, 200)); // tracée dans l'autre sens
    assert_eq!(sel::between((5, 5), (5, 5)), PixelRect::new(5, 5, 1, 1));
}

#[test]
fn keyboard_only_selection_works() {
    let mut c = at(10, 10);
    c.nudge(1, 0);
    assert!(!c.confirm()); // premier coin
    c.nudge(10, 0);
    c.nudge(0, 10);
    c.nudge(-1, 0);
    assert_eq!(c.selection(), PixelRect::new(11, 10, 10, 11));
    assert!(c.confirm());
}

#[test]
fn moves_stay_on_a_screen() {
    for (x, y, dx, dy, to) in [
        (3435, 1438, 10, 10, (3439, 1439)), // coin bas droit du bureau
        (5, 700, -10, 0, (-5, 700)),        // passe sur l'écran voisin
        (5, 100, -10, 0, (0, 100)),         // pas d'écran à cette hauteur
        (-5, 205, 0, -10, (-5, 200)),
    ] {
        let mut c = at(x, y);
        c.nudge(dx, dy);
        assert_eq!(c.at(), to);
    }
}

#[test]
fn a_click_takes_the_window_even_with_a_shaky_hand() {
    let mut c = at(0, 0);
    assert_eq!(c.selection(), MAIN); // survol du bureau : l'écran
    c.move_to((100, 100));
    assert_eq!(c.selection(), WINDOW);
    c.press((100, 100));
    c.move_to((102, 101));
    assert!(c.release((103, 102), false));
    assert_eq!(c.selection(), WINDOW);
}

/// Une vidéo suit la fenêtre cliquée, mais garde en place une zone tracée, même par-dessus elle.
#[test]
fn only_a_click_picks_the_window() {
    let mut c = at(100, 100);
    c.press((100, 100));
    c.release((100, 100), false);
    assert_eq!(c.picked(), Some((100, 100)));
    let mut drawn = at(100, 100);
    drawn.press((100, 100));
    drawn.release((400, 300), false);
    assert_eq!(drawn.picked(), None);
    let mut changed = at(100, 100); // cliquée avec Alt, puis ajustée à la souris : ce n'est plus la fenêtre
    changed.press((100, 100));
    changed.release((100, 100), true);
    changed.press((840, 650));
    changed.release((700, 500), false);
    assert_eq!(changed.picked(), None);
    let mut arrows = at(100, 100); // ajustée aux flèches : pas davantage
    arrows.press((100, 100));
    arrows.release((100, 100), true);
    arrows.nudge(-10, 0);
    assert!(arrows.confirm());
    assert_eq!(arrows.picked(), None);
}

#[test]
fn window_mode_never_draws_a_zone() {
    let mut c = at(100, 100);
    c.confirm(); // un coin posé en mode Zone
    c.set_windows_only(true);
    assert!(!c.drawing());
    c.press((10, 10));
    c.move_to((100, 100));
    assert!(!c.drawing());
    assert!(c.release((700, 500), false)); // la fenêtre sous le relâchement
    assert_eq!(c.selection(), WINDOW);

    let mut keyboard = at(100, 100);
    keyboard.set_windows_only(true);
    assert!(keyboard.confirm()); // une seule fois Entrée
    assert_eq!(keyboard.selection(), WINDOW);
}

#[test]
fn enter_twice_takes_the_window() {
    let mut c = at(100, 100);
    assert!(!c.confirm());
    assert!(c.confirm());
    assert_eq!(c.selection(), WINDOW);
}

#[test]
fn a_window_can_be_adjusted() {
    let mut c = at(100, 100);
    c.press((100, 100));
    assert!(!c.release((100, 100), true));
    c.nudge(-10, 0);
    assert_eq!(c.selection(), PixelRect::new(50, 60, 790, 600));
    assert!(c.confirm());
}

#[test]
fn a_drag_validates() {
    let mut c = at(0, 0);
    c.press((100, 100));
    c.move_to((150, 140));
    assert!(c.release((199, 149), false));
    assert_eq!(c.selection(), PixelRect::new(100, 100, 100, 50));
}

#[test]
fn adjusting_moves_either_corner() {
    let mut c = at(0, 0);
    c.press((100, 100));
    assert!(!c.release((199, 149), true));
    c.move_to((500, 500)); // souris sans bouton : la zone reste
    c.nudge(1, 0);
    assert_eq!(c.selection(), PixelRect::new(100, 100, 101, 50));
    c.swap_corners();
    c.nudge(0, -10);
    assert_eq!(c.selection(), PixelRect::new(100, 90, 101, 60));
    c.press((205, 85)); // coin haut droit, le plus proche
    assert_eq!(c.selection(), PixelRect::new(100, 85, 106, 65));
    assert!(c.release((205, 85), false));
}

#[test]
fn a_corner_fixed_with_the_keyboard_can_be_followed_by_the_mouse() {
    let mut c = at(10, 10);
    c.confirm();
    c.move_to((30, 30));
    c.press((40, 50));
    assert!(c.release((40, 50), false));
    assert_eq!(c.selection(), PixelRect::new(10, 10, 31, 41));
}

/// CAP-15 : proportions tenues dans les quatre sens, sans quitter l'écran.
#[test]
fn a_ratio_is_kept() {
    let (left, right) = (PixelRect::new(-1000, 0, 1000, 800), PixelRect::new(0, 0, 1000, 800));
    for (x, y, to_x, to_y, ratio) in [(100, 100, 420, 180, 16.0 / 9.0), (600, 600, 300, 100, 1.0), (600, 300, 100, 700, 4.0 / 3.0), (900, 700, 999, 799, 9.0 / 16.0), (-900, 700, -10, 799, 1.0)] {
        let mut c = SelectionCursor::new(vec![left, right], (100, 100), move |_| right);
        c.ratio = Some(ratio);
        c.press((x, y));
        c.move_to((to_x, to_y));
        let zone = c.selection();
        assert!((zone.width as f64 - zone.height as f64 * ratio).abs() <= 1.01, "{zone:?}");
        assert_eq!(zone.intersect(if x < 0 { left } else { right }), zone);
        assert!(zone.contains(x, y));
        c.release((to_x, to_y), true);
        c.swap_corners();
        assert!((c.selection().width - zone.width).abs() <= 2); // même zone, à l'arrondi près
        assert!(c.selection().intersect(zone).width >= zone.width - 2);
    }
}

#[test]
fn a_ratio_holds_for_a_window_that_overflows_the_screens() {
    let mut c = SelectionCursor::new(vec![MAIN], (100, 100), |_| PixelRect::new(-40, -20, 400, 300));
    c.ratio = Some(1.0);
    c.confirm();
    c.confirm(); // la fenêtre, dont le coin n'est sur aucun écran
    assert_eq!(c.selection().width, c.selection().height);
}

#[test]
fn a_preset_asks_for_its_shape_only_on_a_zone() {
    let shape = ZoneShape { width: 1280, height: 720, fixed: true };
    let preset: Preset = Preset { name: "Blog".into(), shape: Some(shape), target: CaptureTarget::File, ..Default::default() };
    assert_eq!(preset.request().shape, Some(shape));
    assert_eq!(preset.request().pointer, Some(false));
    assert_eq!(Preset { kind: CaptureKind::Window, ..preset.clone() }.request().shape, None);
    assert_eq!(Preset { shape: Some(ZoneShape { width: 0, ..shape }), ..preset.clone() }.request().shape, None);
    // Tel que le C# l'écrit, `IsValid` compris.
    let read: Preset = serde_json::from_str(r#"{"Name":"Blog","Kind":"Zone","Use":"Photo","Shape":{"Width":1280,"Height":720,"Fixed":true,"IsValid":true},"Pointer":false,"Target":"File","Hotkey":null}"#).unwrap();
    assert_eq!(read, preset);
    assert_eq!(shape.display(), strings::format(strings::SELECTOR_SIZE, &[&1280, &720]));
    assert_eq!(ZoneShape::CHOICES[3].display(), "16:9");
}

#[test]
fn the_frame_never_covers_the_zone() {
    for (scale, width, height) in [(1.0, 300.0, 200.0), (1.5, 300.0, 200.0), (2.0, 7.0, 3.0)] { // la dernière, plus petite que ses crochets
        let zone = Rect::new(100.0 / scale, 80.0 / scale, width / scale, height / scale);
        let lines = sel::frame(zone, 1.0 / scale);
        assert!(lines.iter().any(|l| l.0 == AMBER));
        for (_, r) in lines {
            let over = zone.intersect(r);
            assert!(over.is_empty() || over.width < 1e-6 || over.height < 1e-6, "{r:?} couvre {over:?}");
            if width > 60.0 {
                for v in [r.x, r.y, r.right(), r.bottom()] { assert!(((v * scale).round() - v * scale).abs() < 1e-6); } // pixels entiers : traits nets
            }
        }
    }
}

#[test]
fn sides_are_marked_in_the_middle() {
    for (width, height, expected) in [(300.0, 200.0, 12), (300.0, 60.0, 10)] { // côtés courts : sans repère, il toucherait les crochets
        let amber: Vec<Rect> = sel::frame(Rect::new(100.0, 80.0, width, height), 1.0).into_iter().filter(|l| l.0 == AMBER).map(|l| l.1).collect();
        assert_eq!(amber.len(), expected);
        assert_eq!(amber.iter().filter(|r| r.x + r.width / 2.0 == 100.0 + width / 2.0).count(), 2);
        assert_eq!(amber.iter().filter(|r| r.y + r.height / 2.0 == 80.0 + height / 2.0).count(), expected - 10);
    }
}

// --- HDR ---

fn half(v: f32) -> u16 {
    // Les valeurs des essais : le demi-flottant le plus proche, au pair.
    let bits = v.to_bits();
    let (sign, exponent, mantissa) = ((bits >> 16 & 0x8000) as u16, (bits >> 23 & 255) as i32 - 112, bits & 0x7F_FFFF);
    if v.is_nan() { return 0x7E00; }
    if v.is_infinite() || exponent >= 31 { return sign | 0x7C00; }
    if exponent <= 0 {
        let mantissa = mantissa | 0x80_0000;
        let shift = (14 - exponent).min(31) as u32;
        return sign | ((mantissa >> shift) + u32::from(mantissa & ((1 << shift) - 1) > (1 << (shift - 1)) || (mantissa & ((1 << shift) - 1) == (1 << (shift - 1)) && mantissa >> shift & 1 == 1))) as u16;
    }
    let up = u32::from(mantissa & 0x1FFF > 0x1000 || (mantissa & 0x1FFF == 0x1000 && mantissa >> 13 & 1 == 1));
    sign | (((exponent as u32) << 10 | mantissa >> 13) + up) as u16
}

fn sdr(white: f32, r: f32, g: f32, b: f32) -> (u32, u32, u32) {
    let mut px = [0];
    HdrToSdr::new(white).convert(&[half(r), half(g), half(b), half(1.0)], &mut px);
    assert_eq!(px[0] >> 24, 0xFF);
    (px[0] >> 16 & 255, px[0] >> 8 & 255, px[0] & 255)
}

/// CAP-10 : un contenu SDR ressort à l'identique, quelle que soit la luminosité réglée.
#[test]
fn sdr_content_is_unchanged_on_an_hdr_display() {
    for white in [1.0, 1.8, 2.75, 6.0] {
        for v in 0..256 {
            let s = v as f32 / 255.0;
            let linear = white * if s <= 0.04045 { s / 12.92 } else { ((s + 0.055) / 1.055).powf(2.4) };
            assert_eq!(sdr(white, linear, linear, linear), (v, v, v), "blanc {white}");
        }
    }
}

#[test]
fn hdr_content_keeps_its_hue() {
    assert_eq!(sdr(5.0, 15.0, 7.5, 1.5), (255, 188, 89)); // mesuré sur écran réel en P-03
    assert_eq!(sdr(1.0, 0.2, 1.0, 4.0), (63, 137, 255));
    assert_eq!(sdr(2.0, 8.0, 8.0, 8.0), (255, 255, 255));
}

#[test]
fn odd_hdr_values_do_not_break_the_conversion() {
    assert_eq!(sdr(1.0, -0.5, 1.0, -0.1), (0, 255, 0)); // hors de l'espace sRGB
    assert_eq!(sdr(1.0, f32::INFINITY, f32::INFINITY, f32::INFINITY), (255, 255, 255));
    assert_eq!(sdr(1.0, f32::NAN, 2.0, f32::NEG_INFINITY), (0, 255, 0));
}

/// Chaque demi-flottant, en gris et en mélange : empreintes des sorties de `HdrToSdr.cs` (.NET 10), au bit près.
#[test]
fn every_half_converts_as_in_the_csharp_version() {
    let mut input = vec![0u16; 65536 * 8];
    for (i, px) in input.chunks_mut(8).enumerate() {
        let i = i as u16;
        px.copy_from_slice(&[i, i, i, 0, i, i.wrapping_mul(7).wrapping_add(13), i.wrapping_mul(31).wrapping_add(5), 0]);
    }
    for (white, expected) in [(1.0, 0x4fb8222ba456e112u64), (1.8, 0xdb8d8e4f618063a4), (2.75, 0x8b35961c9c926f36), (3.3, 0x8c37446b61bcd262), (5.0, 0x321469a4f76a8405), (6.0, 0xc3ebf23e466fc1cb), (12.5, 0x06509219950a7d08)] {
        let mut out = vec![0; 65536 * 2];
        HdrToSdr::new(white).convert(&input, &mut out);
        assert_eq!(out.iter().fold(14695981039346656037u64, |h, p| (h ^ *p as u64).wrapping_mul(1099511628211)), expected, "blanc {white}");
    }
}

#[test]
fn bands_and_row_padding_give_the_same_image() {
    let (width, height, stride) = (37, 101, 37 * 4 + 12);
    let data: Vec<u16> = (0..stride * height).map(|i| (i * 2_654_435 % 65536) as u16).collect();
    let convert = HdrToSdr::new(2.75);
    let (mut whole, mut rows) = (vec![0; width * height], vec![0; width * height]);
    convert.convert_image(&data, stride, width, &mut whole);
    for (y, row) in rows.chunks_mut(width).enumerate() { convert.convert(&data[y * stride..][..width * 4], row); }
    assert!(whole == rows);
}

/// `cargo test --release -p crow-core --test capture_selection -- --ignored --nocapture`
#[test]
#[ignore = "mesure de durée"]
fn time_of_a_4k_conversion() {
    let white = 2.5;
    for (what, limit) in [("contenu SDR", half(2.5)), ("contenu tout HDR", 0x7BFF)] {
        let data: Vec<u16> = (0..3840u64 * 2160 * 4).map(|i| { let v = (i.wrapping_mul(2_654_435_761) >> 8) as u16; if limit == 0x7BFF { 0x4200 + v % 0x1000 } else { v % limit } }).collect();
        let mut out = vec![0; 3840 * 2160];
        let start = std::time::Instant::now();
        let convert = HdrToSdr::new(white);
        let made = start.elapsed();
        let mut best = Duration::MAX;
        for _ in 0..10 {
            let start = std::time::Instant::now();
            convert.convert_image(&data, 3840 * 4, 3840, &mut out);
            best = best.min(start.elapsed());
        }
        println!("{what} : table {made:?}, image {best:?}");
    }
}

// --- Texte lu ---

/// CAP-19 : un faux lecteur, qui rend une ligne par barre noire qu'il voit (le bleu dit laquelle).
#[test]
fn text_is_read_once_and_in_order() {
    let places = [40, 2352, 2380, 4900]; // deux lignes dans le recouvrement des bandes
    let mut pixels = vec![0xFFFF_FFFFu32; 900 * 5000];
    for (i, y) in places.iter().enumerate() {
        for row in *y..y + 14 { pixels[row * 900..row * 900 + 900].fill(0xFF00_0000 + 50 * (i as u32 + 1)); }
    }
    let read = |band: &Bitmap| -> std::result::Result<screen_text::Lines, ()> {
        let mut lines = vec![];
        let mut y = 0;
        while y < band.height() {
            let found = (1..=4).find(|i| band.pixel(20, y) == 0xFF00_0000 + 50 * i);
            let Some(which) = found else { y += 1; continue };
            lines.push(vec![TextWord { text: format!("mot{which}"), place: Rect::new(20.0, y as f64, 100.0, 27.0) }]);
            y += 28;
        }
        Ok(lines)
    };
    let lines = screen_text::lines(&Bitmap::from_pixels(&pixels, 900), 32000.0, read).unwrap();
    assert_eq!(lines.iter().map(|l| l[0].text.as_str()).collect::<Vec<_>>(), ["mot1", "mot2", "mot3", "mot4"]);
    for (line, y) in lines.iter().zip(places) { assert!((line[0].place.y - y as f64).abs() <= 1.0, "{:?}", line[0].place); }
    assert_eq!(screen_text::text(&lines[..1]), "mot1");
    assert_eq!(screen_text::text(&[]), "");
}

#[test]
fn languages_are_those_installed() {
    for (listed, mine, expected) in [
        ("List of available languages in \"/usr/share/tesseract-ocr/5/tessdata/\" (3):\neng\nfra\nosd\n", "fra", Some("fra+eng")),
        ("List of available languages (2):\neng\nosd\n", "deu", Some("eng")),
        ("List of available languages (2):\nosd\nspa\n", "fra", Some("spa")),
        ("List of available languages (1):\nosd\n", "fra", None),
    ] {
        assert_eq!(screen_text::pick(listed, mine).as_deref(), expected);
    }
}

#[test]
fn words_come_line_by_line_without_icons() {
    let table = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n\
        5\t1\t1\t1\t1\t1\t10\t20\t60\t14\t96.5\tBonjour\n\
        5\t1\t1\t1\t1\t2\t80\t20\t40\t14\t91\tCROW\r\n\
        5\t1\t1\t1\t1\t3\t130\t20\t14\t14\t8\t@\n\
        4\t1\t1\t1\t2\t0\t10\t40\t90\t14\t-1\t\n\
        5\t1\t1\t1\t2\t1\t10\t40\t90\t14\t88\tsuite\n";
    let lines = screen_text::words(table);
    assert_eq!(lines.iter().map(|l| l.iter().map(|w| w.text.as_str()).collect()).collect::<Vec<Vec<_>>>(), [vec!["Bonjour", "CROW"], vec!["suite"]]);
    assert_eq!(lines[0][1].place, Rect::new(80.0, 20.0, 40.0, 14.0));
}

#[test]
fn tesseract_gets_a_gray_image() {
    let image = Bitmap::from_pixels(&[0xFFFF_FFFF, 0xFFFF_0000], 2);
    assert_eq!(screen_text::pgm(&image), [b"P5\n2 1\n255\n".as_slice(), &[255, 76]].concat());
}

// --- Étapes ---

#[test]
fn each_click_is_a_step_and_a_double_click_only_one() {
    let (mut steps, mut shots) = (StepRecorder::new(), vec![]);
    let names = Arc::new(Mutex::new(vec![]));
    let mut look = |now: f64, at: (i32, i32), left: bool, right: bool| {
        let names = names.clone();
        shots.extend(steps.look(
            Duration::from_secs_f64(now), at, [(left, false), (right, false)], false,
            |p| (p.0 >= 0).then(|| PixelRect::new(100, 200, 50, 40)),
            move |p| { names.lock().unwrap().push(std::thread::current().id()); (p.0 == 110).then(|| "Enregistrer".to_string()) },
            |z| Bitmap::from_pixels(&vec![0xFFFF_FFFF; (z.width * z.height) as usize], z.width),
        ));
        shots.len()
    };
    look(0.0, (110, 220), false, false); // rien d'enfoncé
    let mut click = |t: f64, at, right: bool| { look(t, at, !right, right); look(t + 0.01, at, !right, right); look(t + 0.02, at, false, false) };
    assert_eq!(click(1.0, (110, 220), false), 1);
    assert_eq!(click(1.2, (110, 220), false), 1); // double-clic
    assert_eq!(click(3.0, (-5, 0), false), 1); // la barre de CROW
    assert_eq!(click(5.0, (120, 220), true), 2);
    assert_eq!(shots.iter().map(|s| (s.at, s.right, s.target.as_deref())).collect::<Vec<_>>(), [(pt(10.0, 20.0), false, Some("Enregistrer")), (pt(20.0, 20.0), true, None)]);
    assert!(names.lock().unwrap().iter().all(|id| *id != std::thread::current().id()));
}

#[test]
fn the_click_that_started_the_guide_does_not_count() {
    let mut steps = StepRecorder::new();
    let mut look = |now, down| steps.look(Duration::from_secs(now), (1, 1), [(down, false), (false, false)], true, |_| Some(PixelRect::new(0, 0, 2, 2)), |_| None, |_| Bitmap::from_pixels(&[0; 4], 2));
    assert!(look(0, true).is_none()); // encore enfoncé
    assert!(look(1, false).is_none());
    assert!(look(2, true).unwrap().right); // boutons inversés : le gauche est le « droit »
}
