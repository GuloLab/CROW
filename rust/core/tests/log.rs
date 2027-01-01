//! Seul dans son programme d'essai : le journal est commun à tout le processus.
mod common;
use common::Folder;
use crow_core::log;
use std::{fs, io};

#[test]
fn log_rotates_and_never_writes_exception_messages() {
    let folder = Folder::new();
    log::start_limited(&folder.0, 200);
    for _ in 0..60 { log::info("ligne assez longue pour remplir vite un fichier de deux cents octets, et le faire tourner"); }
    log::info_numbers("dernière", &[59]);
    log::error("échec", &io::Error::other(r"C:\Users\secret"));
    let bad = serde_json::from_str::<u8>("\"secret\"").unwrap_err();
    log::error("échec", &bad);
    let files: Vec<_> = fs::read_dir(&folder.0).unwrap().map(|f| f.unwrap().path()).collect();
    assert_eq!(files.len(), 5);
    let all: String = files.iter().map(|f| fs::read_to_string(f).unwrap()).collect();
    assert!(all.contains("dernière [59]") && all.contains("io Other") && all.contains("json Data") && all.contains("log.rs:"), "{all}");
    assert!(!all.contains("secret"), "{all}");
}
