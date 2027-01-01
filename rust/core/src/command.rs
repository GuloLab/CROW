//! Ligne de commande (TRG-07). Elle est relue telle quelle par l'instance de CROW qui la reçoit : rien n'y est cru sur parole.
use crate::{export, hotkey::HotkeyAction, selection::{CaptureKind, CaptureRequest, CaptureTarget, CaptureUse}, strings};
use std::path::Path;

const MAX_DELAY: u32 = 60;
/// Entre deux arguments transmis. Windows l'interdit dans un chemin.
const BETWEEN: char = '\n';

/// Ordre donné par un programme ou un script.
#[derive(Clone, Debug, PartialEq)]
pub enum Command {
    /// Et les secondes d'attente avant elle.
    Capture(CaptureRequest, u32),
    /// Préréglage à lancer, par son nom ou son rang.
    Preset(String),
    /// Ouvrir la fenêtre de CROW.
    Show,
    /// Ce que fait un raccourci. Linux seulement : sous Wayland, c'est le bureau qui les tient.
    Act(HotkeyAction),
}

pub fn is(message: &str) -> bool { message.starts_with("--") }

/// `folder` : celui d'où la commande est lancée ; un chemin y est relatif.
pub fn pack(args: &[String], folder: &Path) -> String {
    let all: Vec<String> = args.iter().enumerate().map(|(i, a)| if i > 0 && args[i - 1] == "--output" && !a.is_empty() { std::path::absolute(folder.join(a)).unwrap_or_else(|_| a.into()).to_string_lossy().into_owned() } else { a.clone() }).collect();
    all.join(&BETWEEN.to_string())
}

/// L'erreur dit ce qui ne va pas.
pub fn unpack(message: &str) -> Result<Command, String> { read(&message.split(BETWEEN).collect::<Vec<_>>()) }

pub fn read<S: AsRef<str>>(args: &[S]) -> Result<Command, String> {
    if let [one] = args && cfg!(not(windows)) {
        match one.as_ref() {
            "--show" => return Ok(Command::Show),
            "--record" => return Ok(Command::Act(HotkeyAction::Record)),
            "--pause" => return Ok(Command::Act(HotkeyAction::Pause)),
            "--draw" => return Ok(Command::Act(HotkeyAction::Draw)),
            "--pins" => return Ok(Command::Act(HotkeyAction::Pins)),
            _ => {}
        }
    }
    let (mut request, mut preset, mut delay, mut capture) = (CaptureRequest::default(), None, 0, false);
    let mut all = args.iter().map(AsRef::as_ref);
    while let Some(name) = all.next() {
        let mut value = || all.next().filter(|v| !v.is_empty() && !v.contains(BETWEEN)).ok_or_else(|| strings::format(strings::COMMAND_VALUE, &[&name]));
        fn one<T: Copy>(name: &str, given: &str, words: &[(&str, T)]) -> Result<T, String> {
            words.iter().find(|w| w.0.eq_ignore_ascii_case(given)).map(|w| w.1).ok_or_else(|| strings::format(strings::COMMAND_CHOICE, &[&name, &words.iter().map(|w| w.0).collect::<Vec<_>>().join(", ")]))
        }
        match name {
            "--capture" => {
                request.kind = one(name, value()?, &[("zone", CaptureKind::Zone), ("window", CaptureKind::Window), ("screen", CaptureKind::Screen), ("all", CaptureKind::AllScreens), ("last", CaptureKind::LastZone)])?;
                capture = true;
            }
            "--to" => (request.usage, request.target) = one(name, value()?, &[("editor", (CaptureUse::Photo, CaptureTarget::Editor)), ("clipboard", (CaptureUse::Photo, CaptureTarget::Clipboard)), ("file", (CaptureUse::Photo, CaptureTarget::File)), ("pin", (CaptureUse::Pin, CaptureTarget::Editor))])?,
            "--output" => {
                let path = Path::new(value()?);
                if !path.is_absolute() || path.parent().is_none() || path.file_name().is_none() || !path.extension().is_some_and(|e| export::FORMATS.iter().any(|f| e.eq_ignore_ascii_case(f))) { return Err(strings::format(strings::COMMAND_OUTPUT, &[&export::FORMATS.map(|f| format!(".{f}")).join(", ")])); }
                (request.usage, request.target, request.output) = (CaptureUse::Photo, CaptureTarget::File, Some(path.into()));
            }
            "--pointer" => request.pointer = Some(one(name, value()?, &[("yes", true), ("no", false)])?),
            "--delay" => {
                let given = value()?;
                delay = Some(given).filter(|g| g.bytes().all(|b| b.is_ascii_digit())).and_then(|g| g.parse().ok()).filter(|d| *d <= MAX_DELAY).ok_or_else(|| strings::format(strings::COMMAND_DELAY, &[&MAX_DELAY]))?;
            }
            "--preset" => preset = Some(value()?.to_owned()),
            _ => return Err(strings::format(strings::COMMAND_UNKNOWN, &[&name])),
        }
    }
    match preset {
        Some(name) if !capture && args.len() == 2 => Ok(Command::Preset(name)),
        None if capture => Ok(Command::Capture(request, delay)),
        _ => Err(strings::COMMAND_NOTHING.into()),
    }
}
