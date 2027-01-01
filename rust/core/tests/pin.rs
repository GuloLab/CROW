//! OVL-02 : place, zoom et opacité des captures épinglées.
use crow_core::{PixelRect, pin::*};

const LEFT: PixelRect = PixelRect::new(-2560, 100, 2560, 1440);
const MAIN: PixelRect = PixelRect::new(0, 0, 3440, 1440);

#[test]
fn starts_where_it_was_taken() {
    let zone = PixelRect::new(-300, 200, 640, 360); // à cheval sur deux écrans
    assert_eq!(start(640, 360, Some(zone), MAIN, &[LEFT, MAIN]), zone);
}

#[test]
fn a_whole_screen_is_reduced_and_centered() {
    assert_eq!(start(3440, 1440, Some(MAIN), MAIN, &[LEFT, MAIN]), PixelRect::new(860, 360, 1720, 720));
    let all = start(6000, 1540, Some(PixelRect::new(-2560, 0, 6000, 1540)), LEFT, &[LEFT, MAIN]);
    assert_eq!(all.intersect(LEFT), all);
    assert!((all.width as f64 / all.height as f64 - 6000.0 / 1540.0).abs() < 0.01);
}

#[test]
fn from_the_editor_it_is_centered_at_its_size() {
    assert_eq!(start(200, 150, None, MAIN, &[MAIN]), PixelRect::new(1620, 645, 200, 150));
    assert_eq!(PixelRect { y: 0, ..start(1, 100_000, None, MAIN, &[MAIN]) }, PixelRect::new(1719, 0, 1, 720));
}

#[test]
fn zoom_keeps_the_point_under_the_mouse() {
    let mut now = PixelRect::new(100, 100, 400, 200);
    assert_eq!(zoomed(now, (200, 150), 2.0, 400, 200), PixelRect::new(0, 50, 800, 400));
    assert_eq!(zoomed(PixelRect::new(0, 50, 800, 400), (200, 150), 1.0, 400, 200), now);
    for _ in 0..60 { now = zoomed(now, (200, 150), now.width as f64 / 400.0 / 1.1, 400, 200); }
    assert_eq!((now.width, now.height), (48, 24)); // toujours assez grande pour être reprise
    assert!(now.contains(200, 150));
    for _ in 0..90 { now = zoomed(now, (200, 150), now.width as f64 / 400.0 * 1.1, 400, 200); }
    assert_eq!(now.width, 3200);
    assert_eq!(zoomed(PixelRect::new(0, 0, 4096, 10), (0, 0), 5.0, 4096, 10).width, 8192);
    assert_eq!(zoomed(PixelRect::new(0, 0, 10_000, 10), (0, 0), 5.0, 20_000, 20).width, 20_000); // jamais moins que 100 %
    let tiny = zoomed(PixelRect::new(0, 0, 10, 10), (0, 0), 0.1, 10, 10);
    assert_eq!((tiny.width, tiny.height), (10, 10));
}

#[test]
fn a_notch_stops_at_the_real_size_and_opacity_at_its_limits() {
    assert_eq!(notched(0.93, 1), 1.0);
    assert_eq!(notched(1.08, -1), 1.0);
    assert!((notched(1.0, 1) - 1.1).abs() < 1e-9);
    assert_eq!((faded(1.0, 0.1), faded(0.5, -0.1), faded(0.2, -0.1)), (1.0, 0.4, 0.2));
}
