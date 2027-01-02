//! Impr. écran reste à CROW, même quand une de ses fenêtres a le clavier.
#![cfg(windows)]
#![allow(unsafe_code)] // une vraie touche, et la réponse de Windows
use std::{process::{Child, Command}, sync::atomic::{AtomicUsize, Ordering::Relaxed}, thread::sleep, time::{Duration, Instant}};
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

/// Appuis entendus, sur 5, par le hook d'un programme dont la fenêtre a le clavier. `raw` : il est abonné au clavier brut, comme winit le fait de lui-même.
fn heard_by_own_hook(raw: bool) -> usize {
    #[repr(C)]
    struct Device { page: u16, usage: u16, flags: u32, window: HWND }
    #[link(name = "user32")]
    unsafe extern "system" { fn RegisterRawInputDevices(devices: *const Device, count: u32, size: u32) -> i32; }
    static HEARD: AtomicUsize = AtomicUsize::new(0);
    unsafe extern "system" fn hook(code: i32, w: WPARAM, l: LPARAM) -> LRESULT {
        if code >= 0 && w.0 as u32 == WM_KEYDOWN { HEARD.fetch_add(1, Relaxed); }
        unsafe { CallNextHookEx(None, code, w, l) }
    }
    HEARD.store(0, Relaxed);
    let pressing = AtomicUsize::new(0); // 0 : pas encore devant ; 1 : à toi ; 2 : fini
    std::thread::scope(|s| {
        s.spawn(|| unsafe {
            let window = CreateWindowExW(WINDOW_EX_STYLE(0), w!("STATIC"), w!("témoin"), WS_POPUP | WS_VISIBLE, 0, 0, 200, 200, None, None, None, None).unwrap();
            if raw { assert_ne!(RegisterRawInputDevices(&Device { page: 1, usage: 6, flags: 0, window }, 1, size_of::<Device>() as u32), 0); }
            let hook = SetWindowsHookExW(WH_KEYBOARD_LL, Some(hook), None, 0).unwrap();
            while pressing.load(Relaxed) < 2 {
                let mut m = MSG::default();
                while PeekMessageW(&mut m, None, 0, 0, PM_REMOVE).as_bool() { DispatchMessageW(&m); }
                if GetForegroundWindow() != window { mouse_event(MOUSEEVENTF_MOVE, 0, 0, 0, 0); let _ = SetForegroundWindow(window); } else if pressing.load(Relaxed) == 0 { pressing.store(1, Relaxed); }
                sleep(Duration::from_millis(1));
            }
            if raw { RegisterRawInputDevices(&Device { page: 1, usage: 6, flags: 1, window: HWND::default() }, 1, size_of::<Device>() as u32); } // 1 : se désabonner
            let _ = UnhookWindowsHookEx(hook);
            let _ = DestroyWindow(window);
        });
        let ready = until(|| pressing.load(Relaxed) == 1);
        if ready { for _ in 0..5 { reaches_windows(); } }
        pressing.store(2, Relaxed);
        assert!(ready, "le témoin n'a pas le premier plan");
    });
    HEARD.load(Relaxed)
}

#[test]
#[ignore = "presse Impr. écran et bouge la souris : sur une machine où personne ne travaille"]
fn print_screen_stays_with_crow_while_its_selector_has_the_keyboard() {
    assert!(reaches_windows(), "sans CROW, Windows reçoit la touche");
    println!("Témoin, appuis entendus sur 5 : {} sans abonnement au clavier brut, {} avec", heard_by_own_hook(false), heard_by_own_hook(true));
    let folder = std::env::temp_dir().join(format!("crow-touche-{}", std::process::id()));
    std::fs::create_dir_all(&folder).unwrap();
    std::fs::write(folder.join("settings.json"), r#"{"FormatVersion":1,"FirstRunDone":true,"CaptureHotkey":"PrintScreen"}"#).unwrap();
    let crow = Crow(Command::new(env!("CARGO_BIN_EXE_Crow")).env("CROW_ESSAI", &folder).env("CROW_ESSAI_NOM", "touche").spawn().unwrap());
    let leads = || { let mut id = 0; unsafe { GetWindowThreadProcessId(GetForegroundWindow(), Some(&mut id)); } id == crow.0.id() };
    let selector = || unsafe { FindWindowW(None, w!("Sélecteur de CROW")) }.ok().filter(|w| unsafe { IsWindowVisible(*w).as_bool() });

    assert!(until(|| { !reaches_windows() && until(|| selector().is_some()) }), "la touche n'ouvre pas le sélecteur");
    assert!(until(|| { if let Some(w) = selector() { unsafe { mouse_event(MOUSEEVENTF_MOVE, 0, 0, 0, 0); let _ = SetForegroundWindow(w); } } leads() }), "CROW n'a pas le premier plan");
    let lost = (0..50).filter(|i| { unsafe { mouse_event(MOUSEEVENTF_MOVE, if i % 2 == 0 { 40 } else { -40 }, 0, 0, 0); } reaches_windows() }).count();
    println!("Appuis arrivés à Windows, sur 50 : {lost}");
    assert!(leads(), "CROW a perdu le premier plan");
    assert_eq!(lost, 0);
    drop(crow);
    let _ = std::fs::remove_dir_all(folder);
}
