//! CROW : capture, vidéo et annotation d'écran.
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
mod app;
mod editor;
mod film;
mod first_run;
mod frozen;
mod guide;
mod history;
mod home;
mod names;
mod overlay;
mod settings;
mod tags;
mod template;
mod ui;
mod update;
mod video;
#[cfg(windows)]
mod windows;
#[cfg(not(windows))]
#[path = "linux/mod.rs"]
mod windows;

use crow_core::command;
use std::path::{Path, PathBuf};
use windows::{shell, single};

/// Ce que demande la ligne de commande.
pub enum Ask { Nothing, AtStartup, Order(String), File(PathBuf) }

fn main() {
    let args: Vec<String> = std::env::args_os().skip(1).map(|a| a.to_string_lossy().into_owned()).collect();
    let folder = std::env::current_dir().unwrap_or_default();
    let ask = match args.as_slice() {
        [one] if one == "--help" => { say(shell::HELP); return; }
        [one] if one == shell::AT_STARTUP => Ask::AtStartup,
        [first, ..] if command::is(first) => {
            let order = command::pack(&args, &folder);
            if let Err(why) = command::unpack(&order) { say(&format!("{why}\n\n{}", shell::HELP)); std::process::exit(2); }
            Ask::Order(order)
        }
        [file] if !file.is_empty() => Ask::File(folder.join(file)), // double-clic sur un projet
        _ => Ask::Nothing,
    };
    // C'était le dossier du projet ouvert : Windows y chercherait des programmes.
    if let Some(mine) = std::env::current_exe().ok().as_deref().and_then(Path::parent) { let _ = std::env::set_current_dir(mine); }

    let show = single::Event::new(&names::show());
    let Some((show, true)) = show else { // une autre instance tourne, peut-être lancée en administrateur
        single::let_others_lead();
        match ask {
            Ask::Order(message) => single::send(&names::open(), &message),
            Ask::File(path) => single::send(&names::open(), &path.to_string_lossy()),
            Ask::Nothing => if let Some((event, _)) = show { event.set(); },
            Ask::AtStartup => {}
        }
        return;
    };
    app::run(ask, show);
}

/// Écrit dans la console d'où CROW est lancé, s'il y en a une.
fn say(text: &str) { single::attach_console(); println!("\n{text}"); }
