//! CAP-12 : une longue page fabriquée, vue par une fenêtre qui défile (StitcherTests.cs).
use crow_core::{Bitmap, scroll_capture::{ScrollCapture, ScrollEnd}, stitcher::{Frame, Stitcher, shift}};
use std::{cell::Cell, convert::Infallible, rc::Rc, sync::{Arc, LazyLock, atomic::{AtomicUsize, Ordering::SeqCst}}, thread, time::Duration};

const WIDTH: usize = 640;
const VIEW: usize = 480;
const HEADER: usize = 50;
const FOOTER: usize = 30;
const TALL: usize = 2600;
const WHITE: u32 = 0xFFFF_FFFF;

struct Random(u64);
impl Random {
    fn next(&mut self, below: u64) -> u64 { self.0 ^= self.0 << 13; self.0 ^= self.0 >> 7; self.0 ^= self.0 << 17; self.0 % below }
}

/// Faux texte : des signes de 5 × 9 pixels, toujours les mêmes pour un même code.
fn write(page: &mut [u32], x: usize, y: usize, signs: &[u64]) {
    for (i, sign) in signs.iter().enumerate() {
        let bits = (sign + 1).wrapping_mul(0x9E37_79B9_7F4A_7C15);
        for p in 0..45 {
            let (col, row) = (x + i * 7 + p % 5, y + p / 5);
            if bits >> p & 1 == 1 && col < WIDTH && (row + 1) * WIDTH <= page.len() { page[row * WIDTH + col] = 0xFF00_0000; }
        }
    }
}
fn word(random: &mut Random, length: u64) -> Vec<u64> { (0..length).map(|_| random.next(26)).collect() }

/// Paragraphes, vides et tableau aux lignes semblables.
static PAGE: LazyLock<Vec<u32>> = LazyLock::new(|| {
    let (mut page, mut random) = (vec![WHITE; WIDTH * TALL], Random(5));
    for y in (20..TALL - 20).step_by(18) {
        if y % 900 < 160 { continue; } // blancs
        if y % 1400 > 1100 {
            page[y * WIDTH + 40..y * WIDTH + 540].fill(0xFF80_8080);
            for row in y..y + 18 { page[row * WIDTH + 40] = 0xFF80_8080; page[row * WIDTH + 540] = 0xFF80_8080; }
            write(&mut page, 60, y + 4, &[(y / 18) as u64 / 10 + 30, (y / 18) as u64 % 10 + 30]);
            continue;
        }
        let length = 40 + random.next(30);
        write(&mut page, 30, y + 4, &word(&mut random, length));
    }
    page
});

fn bitmap(pixels: &[u32], width: usize) -> Bitmap { Bitmap::from_pixels(pixels, width as i32) }

/// `bars` : en-tête et pied fixes, et barre de défilement qui avance.
fn screen(at: usize, bars: bool, blink: usize) -> Bitmap {
    let (room, top) = if bars { (VIEW - HEADER - FOOTER, HEADER) } else { (VIEW, 0) };
    let mut p = vec![0; WIDTH * VIEW];
    p[top * WIDTH..(top + room) * WIDTH].copy_from_slice(&PAGE[at * WIDTH..(at + room) * WIDTH]);
    if bars {
        for y in 0..VIEW {
            for x in 0..WIDTH {
                if !(HEADER..VIEW - FOOTER).contains(&y) {
                    p[y * WIDTH + x] = if y < HEADER { 0xFF20_4060 + (x / 40) as u32 } else { 0xFF80_6040 + (x / 50) as u32 };
                } else if x >= WIDTH - 14 {
                    let thumb = y - HEADER >= at * room / TALL && y - HEADER < (at + room) * room / TALL;
                    p[y * WIDTH + x] = if thumb { 0xFF77_7777 } else { 0xFFDD_DDDD };
                }
            }
        }
    }
    for y in 0..blink { p[(top + 60 + y) * WIDTH + 300] = 0xFF00_0000; }
    bitmap(&p, WIDTH)
}
fn see(at: usize, bars: bool) -> Frame { Frame::new(&screen(at, bars, 0)) }

#[test]
fn a_whole_page_is_rebuilt() {
    let mut s = Stitcher::new(see(0, false));
    let mut at = 0;
    for step in [100, 320, 7, 330, 250, 400, 300, 413] {
        at += step;
        assert_eq!(s.add(see(at, false)), Some(step as i32));
    }
    assert_eq!(s.height(), at + VIEW);
    assert!(s.result().pixels() == PAGE[..(at + VIEW) * WIDTH]);
}

/// Les lignes de la page (sans la barre de défilement) qui ne se retrouvent pas sous l'en-tête.
fn wrong_lines(result: &[u32], lines: usize) -> usize {
    (0..lines).filter(|y| PAGE[y * WIDTH..][..WIDTH - 14] != result[(y + HEADER) * WIDTH..][..WIDTH - 14]).count()
}

#[test]
fn fixed_bars_appear_once() {
    let mut s = Stitcher::new(see(0, true));
    let (mut at, room) = (0, VIEW - HEADER - FOOTER);
    while at + room < TALL {
        let step = 200.min(TALL - room - at);
        at += step;
        assert_eq!(s.add(see(at, true)), Some(step as i32));
    }
    let result = s.result().pixels();
    assert_eq!(s.height(), TALL + HEADER + FOOTER);
    assert_eq!(wrong_lines(&result, TALL), 0);
    assert_eq!(result[(TALL + HEADER) * WIDTH], 0xFF80_6040);
}

#[test]
fn the_end_and_a_lost_thread_are_told_apart() {
    let mut s = Stitcher::new(see(300, true));
    assert_eq!(s.add(see(300, true)), Some(0));
    assert_eq!(s.add(Frame::new(&screen(300, true, 14))), Some(0)); // curseur qui clignote
    assert_eq!(s.add(see(1200, true)), None); // trop loin : rien n'est ajouté
    assert_eq!(s.add(see(200, true)), Some(-100)); // remonté au-dessus : connu, rien n'est ajouté
    assert_eq!(s.add(see(500, true)), Some(200)); // revenu à portée, la suite reprend
    assert_eq!(s.height(), VIEW + 200);
}

/// Un long tableau où le nom et les chiffres changent d'une ligne à l'autre, mais pas le reste : deux vues sans rien en commun ne se raccordent pas.
#[test]
fn rows_that_look_alike_are_not_taken_for_the_same() {
    const ROW: usize = 69;
    let (mut table, mut random) = (vec![WHITE; WIDTH * TALL], Random(3));
    for y in (0..TALL).step_by(ROW) {
        table[y * WIDTH..(y + 1) * WIDTH].fill(0xFF80_8080);
        write(&mut table, 90, y + 24, &word(&mut random, 14));
        let numbers = word(&mut random, 24);
        write(&mut table, 230, y + 12, &numbers);
        write(&mut table, 230, y + 38, &[40, 41, 42, 43, 44, 45, 46, 47, 48]);
        write(&mut table, 430, y + 24, &[50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63]);
    }
    let look = |at: usize| Frame::new(&bitmap(&table[at * WIDTH..(at + VIEW) * WIDTH], WIDTH));
    for at in (0..200).step_by(31) {
        let near = look(at);
        for far in (at + VIEW..TALL - VIEW).step_by(37) {
            let away = look(far);
            assert_eq!(shift(&near, &away), None, "{at} puis {far}");
            assert_eq!(shift(&away, &near), None, "{far} puis {at}");
        }
    }
    assert_eq!(shift(&look(100), &look(400)), Some(300));
}

/// La barre des tâches, prise dans la zone, change au premier écran : CROW n'y est plus l'application active.
#[test]
fn a_fixed_bar_that_changes_appears_once() {
    for step in [20, 150] {
        let mut first = screen(0, true, 0).pixels();
        first[(VIEW - 10) * WIDTH + 200..][..40].fill(WHITE);
        let mut s = Stitcher::new(Frame::new(&bitmap(&first, WIDTH)));
        let (mut at, room) = (0, VIEW - HEADER - FOOTER);
        while at < 900 {
            at += step;
            assert_eq!(s.add(see(at, true)), Some(step as i32));
        }
        let result = s.result().pixels();
        assert_eq!(wrong_lines(&result, at + room), 0);
        assert_eq!(result[(at + room + HEADER) * WIDTH], 0xFF80_6040);
    }
}

/// Navigateur simulé : chaque cran avance d'une hauteur donnée, en douceur. `push` : ce que l'utilisateur ajoute avec sa molette au énième tour de CROW.
fn browse(notch: i32, push: impl Fn(u32) -> i32 + 'static) -> ScrollCapture<impl FnMut() -> Result<Bitmap, Infallible>, impl FnMut(i32) -> bool> {
    let bottom = (TALL - (VIEW - HEADER - FOOTER)) as f64;
    let (at, to) = (Rc::new(Cell::new(0.0f64)), Rc::new(Cell::new(0.0f64)));
    let (shown, aimed) = (at.clone(), to.clone());
    let (mut seen, mut turns) = (0, 0);
    let mut capture = ScrollCapture::new(&screen(0, true, 0), move || {
        let (a, t) = (shown.get(), aimed.get());
        shown.set(if (t - a).abs() < 8.0 { t } else { (a + t) / 2.0 }); // l'animation avance d'une image à l'autre
        seen += 1;
        Ok(screen(shown.get() as usize, true, if seen % 30 < 15 { 14 } else { 0 }))
    }, move |notches| {
        turns += 1;
        to.set((to.get() + (notches * notch + push(turns)) as f64).clamp(0.0, bottom));
        true
    });
    capture.pause = Duration::from_millis(1);
    capture
}

fn whole(capture: ScrollCapture<impl FnMut() -> Result<Bitmap, Infallible>, impl FnMut(i32) -> bool>) {
    let Ok((image, end)) = capture.run();
    assert_eq!(end, ScrollEnd::Bottom);
    assert_eq!(image.height() as usize, TALL + HEADER + FOOTER);
    let wrong = wrong_lines(&image.pixels(), TALL);
    assert!(wrong <= 14, "{wrong}"); // le curseur qui clignote au premier écran
}

#[test]
fn scrolling_takes_the_whole_page() {
    for notch in [100, 57, 150] { whole(browse(notch, |_| 0)); }
}

/// L'utilisateur tourne aussi la molette : la page part plus loin que la hauteur de la zone, ou remonte.
#[test]
fn a_page_also_pushed_by_hand_is_found_again() {
    for (turn, push) in [(1, 500), (1, 1100), (4, 700), (4, -250)] { whole(browse(100, move |n| if n == turn { push } else { 0 })); }
}

/// Tout l'écran est pris, mais seule une fenêtre au milieu défile, et ses lignes se ressemblent : un faux raccord à moitié juste ne doit pas l'emporter.
#[test]
fn a_window_smaller_than_the_zone_scrolls_too() {
    const WIDE: usize = 1200;
    const HIGH: usize = 800;
    const LEFT: usize = 280;
    const TOP: usize = 228;
    const ROOM: usize = 430;
    let mut random = Random(9);
    let around: Vec<u32> = (0..WIDE * HIGH).map(|i| if (i / WIDE) % 20 < 12 && random.next(4) == 0 { 0xFF00_0000 } else { 0xFFF0_F0F0 }).collect(); // un bureau chargé
    // Comme des lignes de texte presque pareilles : la gauche se répète toutes les 6 rangées, la droite jamais.
    let lines: Rc<Vec<u32>> = Rc::new((0..WIDTH * TALL).map(|i| {
        let (x, y) = (i % WIDTH, i / WIDTH);
        if x < 400 { if ((y % 6) * 7 + x / 5).is_multiple_of(3) { 0xFF00_0000 } else { WHITE } } else if random.next(3) == 0 { 0xFF30_3030 } else { WHITE }
    }).collect());
    for notch in [57, 100] {
        let (at, to) = (Rc::new(Cell::new(0.0f64)), Rc::new(Cell::new(0.0f64)));
        let (aimed, page, desk_around) = (to.clone(), lines.clone(), around.clone());
        let desk = move |at: usize| {
            let mut p = desk_around.clone();
            for y in 0..ROOM { p[(TOP + y) * WIDE + LEFT..][..WIDTH].copy_from_slice(&page[(at + y) * WIDTH..][..WIDTH]); }
            bitmap(&p, WIDE)
        };
        let first = desk(0);
        let mut capture = ScrollCapture::new(&first, move || {
            let (a, t) = (at.get(), aimed.get());
            at.set(if (t - a).abs() < 8.0 { t } else { (a + t) / 2.0 });
            Ok::<_, Infallible>(desk(at.get() as usize))
        }, move |notches| {
            to.set((to.get() + (notches * notch) as f64).clamp(0.0, (TALL - ROOM) as f64));
            true
        });
        capture.pause = Duration::from_millis(1);
        let Ok((image, end)) = capture.run();
        assert_eq!(end, ScrollEnd::Bottom);
        assert_eq!(image.height() as usize, HIGH + TALL - ROOM);
        let result = image.pixels();
        assert_eq!((0..TALL).filter(|y| lines[y * WIDTH..][..WIDTH] != result[(TOP + y) * WIDE + LEFT..][..WIDTH]).count(), 0);
    }
}

#[test]
fn a_lost_page_keeps_what_was_taken() {
    let Ok((image, end)) = browse(390, |_| 0).run(); // un seul cran dépasse presque l'écran
    assert_eq!(end, ScrollEnd::Lost);
    assert!(image.height() as usize >= VIEW);
    assert_eq!(image.pixels()[..HEADER * WIDTH], screen(0, true, 0).pixels()[..HEADER * WIDTH]);
}

fn wait(until: impl Fn() -> bool) {
    for _ in 0..500 {
        if until() { return; }
        thread::sleep(Duration::from_millis(10));
    }
}

#[test]
fn the_user_can_scroll_instead() {
    for auto in [true, false] { // CROW essaie et la souris est reprise, ou choisi d'avance : il ne touche pas à la molette
        let (at, turns) = (Arc::new(AtomicUsize::new(0)), Arc::new(AtomicUsize::new(0)));
        let (shown, turned) = (at.clone(), turns.clone());
        let mut capture = ScrollCapture::new(&screen(0, true, 0), move || Ok::<_, Infallible>(screen(shown.load(SeqCst), true, 0)), move |_| { turned.fetch_add(1, SeqCst); false });
        capture.pause = Duration::from_millis(4);
        let state = capture.state();
        state.set_auto(auto);
        let run = thread::spawn(move || capture.run());
        for to in [60, 150, 260, 420, 300, 520, 700] { // un retour en arrière au milieu
            at.store(to, SeqCst);
            wait(|| state.height() >= VIEW + to);
        }
        assert!(!state.auto());
        state.stop();
        let Ok((image, end)) = run.join().unwrap();
        assert_eq!((end, image.height() as usize, turns.load(SeqCst)), (ScrollEnd::Stopped, VIEW + 700, usize::from(auto)));
    }
}

#[test]
fn a_window_that_does_not_move_is_left_to_the_user() {
    let mut capture = ScrollCapture::new(&screen(0, true, 0), || Ok::<_, Infallible>(screen(0, true, 0)), |_| true);
    capture.pause = Duration::from_millis(1);
    let state = capture.state();
    let run = thread::spawn(move || capture.run());
    wait(|| !state.auto());
    assert!(!state.auto());
    state.stop();
    let Ok((image, _)) = run.join().unwrap();
    assert_eq!(image.height() as usize, VIEW);
}
