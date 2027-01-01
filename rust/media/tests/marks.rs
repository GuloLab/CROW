//! OVL-05 à OVL-07, avec une souris, un clavier et une webcam simulés.
use crow_core::PixelRect;
use crow_media::{TICKS_PER_SECOND as SECOND, marks::{key::*, *}, recording::Place, webcam::*};
use std::collections::HashSet;

struct Desk { marks: InputMarks, pressed: HashSet<u16>, asked: HashSet<u16>, mouse: (f64, f64), frame: i64 }

impl Desk {
    fn new() -> Desk {
        let own = Shortcut { modifiers: MOD_CONTROL | MOD_SHIFT, key: F1 + 7 };
        Desk { marks: InputMarks::new(true, true, false, Some(own)), pressed: HashSet::new(), asked: HashSet::new(), mouse: (0.0, 0.0), frame: 0 }
    }
    fn now(&self) -> i64 { self.frame * SECOND / 60 }
    /// Passe à l'image suivante, ces touches étant enfoncées.
    fn read(&mut self, keys: &[u16], typing: bool, resumed: bool, inside: bool) -> Option<KeysMark> {
        self.frame += 1;
        let (at, resumed, pointer) = (self.now(), resumed || self.frame == 1, inside.then_some(self.mouse));
        self.marks.read(at, pointer, typing, resumed, |k| {
            self.asked.insert(k);
            (keys.contains(&k), self.pressed.remove(&k))
        });
        self.marks.keys(at)
    }
    fn next(&mut self, keys: &[u16]) -> Option<KeysMark> { self.read(keys, true, false, true) }
    fn shown(&mut self, keys: &[u16]) -> Option<(u8, u16, u32)> { self.next(keys).map(|k| (k.shortcut.modifiers, k.shortcut.key, k.count)) }
    fn wait(&mut self, seconds: f64) { for _ in 0..(seconds * 60.0).ceil() as i32 { self.next(&[]); } }
    fn clicks(&self) -> Vec<ClickMark> { self.marks.clicks(self.now()) }
}

const C: u16 = A + 2;
const S: u16 = A + 18;

#[test]
fn the_pause_hotkey_is_not_in_the_video() {
    let mut d = Desk::new();
    d.next(&[]);
    d.next(&[CONTROL, SHIFT]);
    assert_eq!(None, d.next(&[CONTROL, SHIFT, F1 + 7]));
    d.next(&[]);
    d.next(&[CONTROL]);
    assert!(d.next(&[CONTROL, F1 + 7]).is_some()); // un autre raccourci avec la même touche se voit
}

#[test]
fn typed_text_is_never_read() {
    let mut d = Desk::new();
    d.next(&[]);
    for k in [A, N0 + 7, SPACE, OEM_1 + 5, NUMPAD0 + 3, RETURN] {
        assert_eq!(None, d.next(&[k]));
        assert_eq!(None, d.next(&[SHIFT, k]));
    }
    assert!(!d.asked.contains(&A)); // pas même demandé au système
    assert_eq!(None, d.next(&[CONTROL, MENU, RMENU, N0])); // AltGr+0 : @
    assert_eq!(None, d.next(&[CONTROL, LMENU, MENU])); // Ctrl+Alt à la place d'AltGr
    assert_eq!(None, d.next(&[CONTROL, LMENU, MENU, N0]));
    d.next(&[LMENU]);
    assert_eq!(None, d.next(&[LMENU, NUMPAD0 + 1])); // Alt+0169 : ©
    d.next(&[]);
    d.next(&[S]); // dernière lettre d'un mot, pas encore relâchée
    assert_eq!(None, d.next(&[S, CONTROL]));
    assert_eq!(None, d.next(&[S, CONTROL]));
    assert_eq!(None, d.next(&[CONTROL]));
    assert!(d.next(&[CONTROL, S]).is_some()); // pressée cette fois après Ctrl
}

#[test]
fn shortcuts_are_shown_then_fade() {
    let mut d = Desk::new();
    d.next(&[]);
    d.next(&[CONTROL]);
    assert_eq!(Some((MOD_CONTROL, C, 1)), d.shown(&[CONTROL, C]));
    for _ in 0..180 { assert_eq!(Some((MOD_CONTROL, C, 1)), d.shown(&[CONTROL, C])); } // gardée enfoncée : une fois, et tant qu'elle l'est
    d.next(&[CONTROL]);
    assert_eq!(Some((MOD_CONTROL, C, 2)), d.shown(&[CONTROL, C]));
    assert_eq!(("Ctrl+C", "Ctrl+C  ×2"), (&*keys_text("Ctrl+C", 1), &*keys_text("Ctrl+C", 2)));
    d.wait(1.2);
    let fading = d.marks.keys(d.now()).unwrap().opacity;
    assert!((0.1..0.9).contains(&fading));
    d.wait(0.2);
    assert_eq!(None, d.marks.keys(d.now()));
    assert_eq!(Some((0, F1 + 4, 1)), d.shown(&[F1 + 4]));
    d.next(&[CONTROL]);
    assert_eq!(Some((MOD_CONTROL, LEFT, 1)), d.shown(&[CONTROL, LEFT]));
    assert_eq!(Some((MOD_CONTROL, N0 + 1, 1)), d.shown(&[CONTROL, N0 + 1]));
    d.next(&[SHIFT, CONTROL]);
    assert_eq!(Some((MOD_CONTROL | MOD_SHIFT, Z, 1)), d.shown(&[SHIFT, CONTROL, Z]));
}

#[test]
fn keys_for_another_window_or_during_a_pause_are_ignored() {
    let mut d = Desk::new();
    d.next(&[]);
    d.read(&[CONTROL], false, false, true);
    d.asked.clear();
    assert_eq!(None, d.read(&[CONTROL, A + 21], false, false, true));
    assert!(!d.asked.contains(&(A + 21)));
    assert_eq!(None, d.next(&[CONTROL, A + 21])); // enfoncée avant le retour à la fenêtre
    assert_eq!(None, d.read(&[F1], true, true, true)); // enfoncée pendant la pause
    d.pressed.insert(LBUTTON);
    d.read(&[], true, true, true);
    assert!(d.clicks().is_empty());
}

#[test]
fn clicks_follow_the_button() {
    let mut d = Desk::new();
    d.mouse = (50.0, 60.0);
    d.next(&[]);
    d.next(&[LBUTTON]);
    d.mouse = (80.0, 60.0);
    d.next(&[LBUTTON]);
    assert_eq!(vec![ClickMark { main: true, x: 80.0, y: 60.0, size: 1.0, opacity: 1.0 }], d.clicks());
    d.next(&[]);
    d.mouse = (500.0, 500.0);
    for _ in 0..10 { d.next(&[]); }
    let [fading] = d.clicks()[..] else { panic!() };
    assert_eq!((80.0, 60.0), (fading.x, fading.y)); // reste où le bouton a été relâché
    assert!((0.3..0.7).contains(&fading.opacity));
    d.wait(0.3);
    assert!(d.clicks().is_empty());

    d.pressed.insert(RBUTTON); // plus court qu'une image
    d.next(&[]);
    assert_eq!(vec![ClickMark { main: false, x: 500.0, y: 500.0, size: 1.0, opacity: 1.0 }], d.clicks());
    d.wait(0.4);
    d.read(&[LBUTTON], true, false, false); // enfoncé ailleurs, puis glissé jusqu'ici
    d.next(&[LBUTTON]);
    assert!(d.clicks().is_empty());

    d.next(&[]);
    d.next(&[RBUTTON]);
    d.next(&[]);
    d.wait(0.2);
    d.next(&[LBUTTON]); // un bouton reste tenu pendant que le clic d'avant disparaît
    for _ in 0..30 { d.next(&[LBUTTON]); }
    assert_eq!(vec![ClickMark { main: true, x: 500.0, y: 500.0, size: 1.0, opacity: 1.0 }], d.clicks());
}

#[test]
fn marks_stay_on_the_filmed_pointer() {
    let mut marks = InputMarks::new(true, false, false, None);
    for (time, x) in [(1000, 0), (2000, 100), (3000, 100), (4000, 300)] { marks.follow(time, (x, 7)); }
    assert_eq!([0.0, 0.0, 50.0, 100.0, 200.0, 300.0], [500, 1000, 1500, 2500, 3500, 9000].map(|t| marks.pointer_at(t).0));
    marks.follow(SECOND * 2, (300, 7)); // les anciens instants sont oubliés
    assert_eq!(300.0, marks.pointer_at(0).0);
}

/// Une image gardée telle quelle.
struct Kept { pixels: Vec<u32>, width: i32, height: i32 }

#[test]
fn marks_are_drawn_in_their_place() {
    let mut d = Desk::new();
    let mut painter = MarkPainter::new(|pixels, width, height| Kept { pixels, width, height }, 640, 360, 1.0);
    d.mouse = (200.0, 100.0);
    d.next(&[]);
    d.next(&[CONTROL]);
    d.next(&[CONTROL, C, LBUTTON]);
    let at = d.now();
    let whole = Place { x: 100.0, y: 50.0, width: 400.0, height: 200.0 };
    let all = painter.draw(&d.marks, at, Some((200.0, 100.0)), whole, 0.5, |s| { assert_eq!((MOD_CONTROL, C), (s.modifiers, s.key)); "Ctrl+C".into() });
    assert_eq!(2, all.len()); // disque et étiquette, sans halo pendant le clic
    let (disc, place, opacity) = &all[0];
    assert_eq!((200.0, 100.0, 1.0), (place.x + place.width / 2.0, place.y + place.height / 2.0, *opacity));
    let center = disc.pixels[(disc.height / 2 * disc.width + disc.width / 2) as usize];
    assert!((145..=160).contains(&(center >> 16 & 0xFF)) && (center & 0xFF) <= 5, "ambre à 60 % : {center:08X}");
    assert_eq!(0, disc.pixels[0]);
    let (label, place, _) = &all[1];
    assert_eq!((label.width as f32, label.height as f32), (place.width, place.height));
    assert!((place.x + place.width / 2.0 - 320.0).abs() <= 1.0 && place.y + place.height < 360.0);
    d.next(&[]);
    for _ in 0..120 { d.next(&[]); }
    let halo = painter.draw(&d.marks, d.now(), Some((200.0, 100.0)), whole, 0.5, |_| unreachable!());
    assert_eq!(1, halo.len());
}

#[test]
fn webcam_stays_inside() {
    for (x, y, width, height) in [(0, 0, 1920, 1080), (-2560, 300, 1080, 1920), (5, 7, 400, 90), (0, 0, 90, 800)] {
        let content = PixelRect::new(x, y, width, height);
        for corner in [WebcamCorner::BottomRight, WebcamCorner::BottomLeft, WebcamCorner::TopRight, WebcamCorner::TopLeft] {
            for size in [WebcamSize::Small, WebcamSize::Medium, WebcamSize::Large] {
                for round in [true, false] {
                    let r = WebcamLook { corner, size, round }.place_in(content);
                    assert_eq!(r, r.intersect(content));
                    assert!((if round { 1.0 } else { 16.0 / 9.0 } - r.width as f64 / r.height as f64).abs() <= 0.12);
                    assert_eq!(matches!(corner, WebcamCorner::BottomLeft | WebcamCorner::TopLeft), r.x - x < content.right() - r.right());
                    assert_eq!(matches!(corner, WebcamCorner::TopLeft | WebcamCorner::TopRight), r.y - y < content.bottom() - r.bottom());
                }
            }
        }
    }
    assert_eq!((9.0 / 16.0, 1.0), WebcamLook::default().kept(1280, 720));
}

#[test]
fn best_format_is_720p_at_30() {
    let best = |formats: &[(i32, i32, f64)]| *formats.iter().min_by(|a, b| penalty(a.0, a.1, a.2).total_cmp(&penalty(b.0, b.1, b.2))).unwrap();
    assert_eq!((1280, 720, 30.0), best(&[(1920, 1080, 30.0), (640, 480, 30.0), (1280, 720, 60.0), (1280, 720, 30.0), (3840, 2160, 30.0), (1280, 720, 5.0)]));
    assert_eq!((640, 480, 30.0), best(&[(640, 480, 30.0), (1280, 720, 10.0)])); // fluide plutôt que fine
}

#[test]
fn a_camera_gives_its_last_image_until_closed() {
    let camera = Webcam::default();
    let mut seen = 0;
    camera.put(64, 48, |p| p.fill(7));
    assert!(camera.read(&mut seen, |p, w, h| assert_eq!((64 * 48 * 4, 64, 48, 7), (p.len(), w, h, p[0]))));
    assert!(!camera.read(&mut seen, |_, _, _| panic!()));
    camera.clear(); // débranchée
    assert!(camera.read(&mut seen, |p, w, h| assert_eq!((0, 0, 0), (p.len(), w, h))));
    camera.close();
    camera.put(64, 48, |_| panic!("fermée"));
    assert!(!camera.read(&mut seen, |_, _, _| {}));
}

#[test]
fn a_missing_camera_is_asked_again() {
    let (tried, tries) = std::sync::mpsc::channel();
    let mut count = 0;
    let camera = Webcam::open(move |c| {
        count += 1;
        tried.send(count).unwrap();
        if count == 1 { return Err(std::io::ErrorKind::NotFound.into()); }
        c.put(2, 2, |_| {});
        while !c.is_closed() { std::thread::sleep(std::time::Duration::from_millis(5)); }
        Ok(())
    });
    let wait = std::time::Duration::from_secs(10);
    assert_eq!((Ok(1), Ok(2)), (tries.recv_timeout(wait), tries.recv_timeout(wait)));
    let mut seen = 0;
    for _ in 0..1000 {
        if camera.read(&mut seen, |_, _, _| {}) && !camera.missing() { break; }
        std::thread::sleep(std::time::Duration::from_millis(5));
    }
    assert!(!camera.missing());
    camera.close();
    assert!(tries.recv_timeout(wait).is_err()); // le fil s'arrête
}
