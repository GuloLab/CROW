//! Impr. écran reste à CROW, même quand une de ses fenêtres a le clavier.
#![cfg(windows)]
#![allow(unsafe_code)] // une vraie touche, et la réponse de Windows
use std::{process::{Child, Command}, sync::atomic::{AtomicBool, AtomicIsize, AtomicUsize, Ordering::Relaxed}, thread::sleep, time::{Duration, Instant}};
use windows::{Win32::{Foundation::*, UI::{Input::KeyboardAndMouse::*, WindowsAndMessaging::*}}, core::w};

struct Crow(Child);
impl Drop for Crow { fn drop(&mut self) { let _ = self.0.kill().and_then(|()| self.0.wait()); } }

fn until(mut done: impl FnMut() -> bool) -> bool {
    let end = Instant::now() + Duration::from_secs(20);
    while Instant::now() < end { if done() { return true; } sleep(Duration::from_millis(100)); }
    false
}

/// Presse Impr. écran. Une touche que personne n'a retenue est enfoncée aux yeux de Windows.
fn reaches_windows() -> bool {
    unsafe {
        keybd_event(VK_SNAPSHOT.0 as u8, 0, KEYEVENTF_EXTENDEDKEY, 0);
        sleep(Duration::from_millis(30));
        let seen = GetAsyncKeyState(VK_SNAPSHOT.0 as i32) < 0;
        keybd_event(VK_SNAPSHOT.0 as u8, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, 0);
        sleep(Duration::from_millis(30));
        seen
    }
}

/// Programme de la fenêtre qui a le clavier, et son titre.
fn leader() -> (u32, String) {
    let (mut id, mut title) = (0, [0; 64]);
    unsafe { let w = GetForegroundWindow(); GetWindowThreadProcessId(w, Some(&mut id)); let n = GetWindowTextW(w, &mut title); (id, String::from_utf16_lossy(&title[..n as usize])) }
}
/// Un vrai clic sur le titre d'une fenêtre : Windows lui donne toujours le clavier.
fn click(w: HWND) {
    let mut r = RECT::default();
    unsafe {
        SetWindowPos(w, Some(HWND_TOPMOST), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE).unwrap(); // une autre fenêtre pourrait la couvrir et prendre le clic
        GetWindowRect(w, &mut r).unwrap();
        SetCursorPos(r.left + 200, r.top + 12).unwrap();
        for what in [MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP] { sleep(Duration::from_millis(50)); mouse_event(what, 0, 0, 0, 0); }
    }
    sleep(Duration::from_millis(200));
}
fn pump() { let mut m = MSG::default(); unsafe { while PeekMessageW(&mut m, None, 0, 0, PM_REMOVE).as_bool() { DispatchMessageW(&m); } } sleep(Duration::from_millis(1)); }

/// Appuis entendus, sur 5, par le hook d'un programme dont la fenêtre a le clavier. `raw` : il est abonné à la souris et au clavier bruts, comme winit le fait de lui-même.
fn heard_by_own_hook(raw: bool) -> usize {
    #[repr(C)]
    struct Device { page: u16, usage: u16, flags: u32, window: HWND }
    #[link(name = "user32")]
    unsafe extern "system" { fn RegisterRawInputDevices(devices: *const Device, count: u32, size: u32) -> i32; }
    const NOTIFY: u32 = 0x2000;
    const REMOVE: u32 = 1;
    static HEARD: AtomicUsize = AtomicUsize::new(0);
    unsafe extern "system" fn hook(code: i32, w: WPARAM, l: LPARAM) -> LRESULT {
        if code >= 0 && w.0 as u32 == WM_KEYDOWN { HEARD.fetch_add(1, Relaxed); }
        unsafe { CallNextHookEx(None, code, w, l) }
    }
    let subscribe = |flags, window| { let all = [2, 6].map(|usage| Device { page: 1, usage, flags, window }); assert_ne!(unsafe { RegisterRawInputDevices(all.as_ptr(), 2, size_of::<Device>() as u32) }, 0); };
    HEARD.store(0, Relaxed);
    let (window, done) = (AtomicIsize::new(0), AtomicBool::new(false));
    std::thread::scope(|s| {
        s.spawn(|| unsafe {
            let make = |style, parent| CreateWindowExW(WINDOW_EX_STYLE(0), w!("STATIC"), w!("témoin"), style, 0, 0, 400, 200, parent, None, None, None).unwrap();
            let (shown, ears) = (make(WS_OVERLAPPEDWINDOW | WS_VISIBLE, None), make(WINDOW_STYLE(0), Some(HWND_MESSAGE)));
            if raw { subscribe(NOTIFY, ears); }
            window.store(shown.0 as isize, Relaxed);
            while !done.load(Relaxed) { pump(); }
            if raw { subscribe(REMOVE, HWND::default()); }
            for w in [shown, ears] { let _ = DestroyWindow(w); }
        });
        s.spawn(|| unsafe { let hook = SetWindowsHookExW(WH_KEYBOARD_LL, Some(hook), None, 0).unwrap(); while !done.load(Relaxed) { pump(); } let _ = UnhookWindowsHookEx(hook); });
        let ready = until(|| { let w = window.load(Relaxed); if w != 0 { click(HWND(w as _)); } leader().0 == std::process::id() });
        if ready { for _ in 0..5 { reaches_windows(); } }
        done.store(true, Relaxed);
        assert!(ready, "le témoin n'a pas le clavier : {:?}", leader());
    });
    HEARD.load(Relaxed)
}

#[test]
#[ignore = "presse Impr. écran et bouge la souris : sur une machine où personne ne travaille"]
fn print_screen_stays_with_crow_while_its_windows_have_the_keyboard() {
    assert!(reaches_windows(), "sans CROW, Windows reçoit la touche");
    println!("Témoin, appuis entendus sur 5 : {} sans abonnement au clavier brut, {} avec", heard_by_own_hook(false), heard_by_own_hook(true));
    let folder = std::env::temp_dir().join(format!("crow-touche-{}", std::process::id()));
    std::fs::create_dir_all(&folder).unwrap();
    std::fs::write(folder.join("settings.json"), r#"{"FormatVersion":1,"FirstRunDone":true,"CaptureHotkey":"PrintScreen"}"#).unwrap();
    let crow = Crow(Command::new(env!("CARGO_BIN_EXE_Crow")).env("CROW_ESSAI", &folder).env("CROW_ESSAI_NOM", "touche").spawn().unwrap());
    let shown = |title| unsafe { FindWindowW(None, title) }.ok().filter(|w| unsafe { IsWindowVisible(*w).as_bool() });

    assert!(until(|| { if let Some(w) = shown(w!("CROW")) { click(w); } leader().0 == crow.0.id() }), "CROW n'a pas le clavier : {:?}", leader());
    assert!(until(|| !reaches_windows()), "fenêtre de CROW : Windows reçoit la touche"); // plusieurs appuis : le hook peut ne pas être encore posé
    assert!(until(|| shown(w!("Sélecteur de CROW")).is_some()), "la touche n'ouvre pas le sélecteur");
    sleep(Duration::from_millis(500));
    println!("Sélecteur ouvert, clavier à {:?}", leader());
    assert_eq!(leader().0, crow.0.id(), "le sélecteur n'a pas le clavier");
    let lost = (0..50).filter(|i| { unsafe { mouse_event(MOUSEEVENTF_MOVE, if i % 2 == 0 { 40 } else { -40 }, 0, 0, 0); } reaches_windows() }).count();
    println!("Appuis arrivés à Windows, sur 50 : {lost}");
    assert_eq!((lost, leader().0), (0, crow.0.id()));
    drop(crow);
    let _ = std::fs::remove_dir_all(folder);
}
