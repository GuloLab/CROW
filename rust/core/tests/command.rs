use crow_core::{command::{self, Command}, selection::{CaptureKind, CaptureRequest, CaptureTarget, CaptureUse}};

#[test]
fn a_command_survives_the_trip_to_the_running_instance() {
    let work = std::env::temp_dir().join("travail");
    let output = std::path::Path::new("images").join("a b.webp");
    let args = ["--capture", "screen", "--output", output.to_str().unwrap(), "--pointer", "yes", "--delay", "3"].map(String::from);
    let request = CaptureRequest { kind: CaptureKind::Screen, pointer: Some(true), target: CaptureTarget::File, output: Some(work.join(output)), ..Default::default() };
    assert_eq!(command::unpack(&command::pack(&args, &work)), Ok(Command::Capture(request, 3)));
    assert_eq!(command::read(&["--preset", "Ma zone"]), Ok(Command::Preset("Ma zone".into())));
    let Ok(Command::Capture(pin, 0)) = command::read(&["--capture", "last", "--to", "PIN"]) else { panic!() };
    assert_eq!(pin.usage, CaptureUse::Pin);
}

#[test]
fn a_wrong_command_is_refused() {
    let wrong: [&[&str]; 12] = [
        &["--capture"], &["--capture", "lune"], &["--delay", "3"], &["--capture", "all", "--delay", "-1"], &["--capture", "all", "--delay", "61"],
        &["--capture", "all", "--output", r"C:\x.exe"], &["--capture", "all", "--output", r"\\serveur\x.png"], &["--capture", "all", "--output", "x.png"],
        &["--capture", "all", "--preset", "a"], &["--inconnu"], &["--startup"], &["--capture", "all", "--output", r"C:\x.jpeg"],
    ];
    for args in wrong { assert!(command::read(args).is_err(), "{args:?}"); }
}

#[test]
fn a_project_path_is_not_a_command() { assert!(!command::is(r"C:\a.crow") && !command::is(r"C:\--capture.crow")); }

/// Un raccourci du bureau les lance : sous Wayland, CROW n'en a pas d'autre.
#[cfg(not(windows))]
#[test]
fn a_linux_desktop_can_launch_what_a_shortcut_does() {
    use crow_core::hotkey::HotkeyAction::*;
    assert_eq!(["--show", "--record", "--pause", "--draw", "--pins"].map(|a| command::read(&[a]).unwrap()), [Command::Show, Command::Act(Record), Command::Act(Pause), Command::Act(Draw), Command::Act(Pins)]);
    assert!(command::read(&["--show", "--draw"]).is_err());
}
