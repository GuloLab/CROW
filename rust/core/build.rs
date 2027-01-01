//! Les textes de l'interface : une constante par entrée de `Strings.resx`, le même fichier que la version C#.
use std::{env, fmt::Write, fs, path::Path};

include!("resx.rs");

const RESX: &str = "../../src/Crow/Resources/Strings.resx";
const PROPS: &str = "../../Directory.Build.props"; // seul endroit où le numéro de version est écrit

fn main() {
    println!("cargo:rerun-if-changed={RESX}");
    println!("cargo:rerun-if-changed={PROPS}");
    println!("cargo:rustc-env=CROW_VERSION={}", between(&fs::read_to_string(PROPS).expect("Directory.Build.props"), "<Version>", "</Version>"));
    println!("cargo:rerun-if-changed=build.rs");
    println!("cargo:rerun-if-changed=resx.rs");
    let xml = fs::read_to_string(RESX).expect("Strings.resx").replace("\r\n", "\n"); // fin de ligne d'un texte, comme la lit un analyseur XML
    let mut code = String::new();
    for (name, value) in entries(&xml) { writeln!(code, "pub const {}: &str = {value:?};", constant(name)).unwrap(); }
    fs::write(Path::new(&env::var("OUT_DIR").unwrap()).join("strings.rs"), code).unwrap();
}

/// `ExportH264` → `EXPORT_H264`. Deux noms confondus ne compileraient pas.
fn constant(name: &str) -> String {
    let c: Vec<char> = name.chars().collect();
    let mut out = String::new();
    for (i, &x) in c.iter().enumerate() {
        let after_lower = i > 0 && (c[i - 1].is_ascii_lowercase() || c[i - 1].is_ascii_digit());
        let ends_capitals = i > 0 && c[i - 1].is_ascii_uppercase() && c.get(i + 1).is_some_and(char::is_ascii_lowercase);
        if x.is_ascii_uppercase() && (after_lower || ends_capitals) { out.push('_'); }
        out.push(x.to_ascii_uppercase());
    }
    out
}
