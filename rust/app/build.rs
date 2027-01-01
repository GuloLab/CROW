//! Compile les fenêtres, et joint au programme son icône, son manifeste et sa version.
use std::{collections::HashMap, env, fs, path::Path};

include!("../core/resx.rs");
const RESX: &str = "../../src/Crow/Resources/Strings.resx";
const PROPS: &str = "../../Directory.Build.props"; // seul endroit où le numéro de version est écrit

fn main() {
    let texts = Path::new(&env::var("OUT_DIR").expect("OUT_DIR")).join("texts.slint");
    fs::write(&texts, self::texts(&fs::read_to_string(RESX).expect("Strings.resx").replace("\r\n", "\n"))).expect("textes");
    println!("cargo:rerun-if-changed={RESX}");
    println!("cargo:rerun-if-changed={PROPS}");
    println!("cargo:rustc-env=CROW_VERSION={}", number());
    println!("cargo:rerun-if-changed=../core/resx.rs");
    let config = slint_build::CompilerConfiguration::new().with_style("fluent".into()).with_library_paths(HashMap::from([("texts".into(), texts)]));
    slint_build::compile_with_config("ui/crow.slint", config).expect("fenêtres");
    if env::var("CARGO_CFG_TARGET_OS").as_deref() != Ok("windows") { return; }
    let root = Path::new("../..");
    let (icon, manifest) = (root.join("branding/crow.ico"), root.join("src/Crow/app.manifest"));
    let file = Path::new(&env::var("OUT_DIR").expect("OUT_DIR")).join("crow.res");
    fs::write(&file, resources(&fs::read(&icon).expect("icône"), &fs::read(&manifest).expect("manifeste"))).expect("ressources");
    println!("cargo:rustc-link-arg-bins={}", file.display());
    println!("cargo:rustc-link-arg-bins=/MANIFEST:NO"); // celui des ressources suffit
    println!("cargo:rerun-if-changed={}", icon.display());
    println!("cargo:rerun-if-changed={}", manifest.display());
}

/// Les textes de l'interface pour les fichiers `.slint` : `T.SelectorZone`. Un texte à compléter (`{0}`) passe par Rust et `strings::format`.
fn texts(xml: &str) -> String {
    let mut out = String::from("export global T {\n");
    for (name, value) in entries(xml) {
        let value = value.replace('\\', "\\\\").replace('"', "\\\"").replace('\n', "\\n");
        out.push_str(&format!("    out property <string> {name}: \"{value}\";\n"));
    }
    out + "}\n"
}

/// Fichier de ressources de Windows, que l'éditeur de liens lit tel quel.
fn resources(ico: &[u8], manifest: &[u8]) -> Vec<u8> {
    let half = |at: usize| u16::from_le_bytes([ico[at], ico[at + 1]]);
    let mut out = vec![0, 0, 0, 0, 32, 0, 0, 0, 0xFF, 0xFF, 0, 0, 0xFF, 0xFF, 0, 0]; // entrée vide qui signe le format
    out.resize(32, 0);
    let mut add = |kind: u16, id: u16, data: &[u8]| {
        for v in [data.len() as u32, 32] { out.extend(v.to_le_bytes()); }
        for v in [0xFFFF, kind, 0xFFFF, id, 0, 0, 0x1030, 0x040C] { out.extend(v.to_le_bytes()); }
        out.extend([0; 8]);
        out.extend(data);
        out.resize(out.len().next_multiple_of(4), 0);
    };
    let count = half(4);
    let mut group = ico[..6].to_vec();
    for i in 0..count {
        let entry = &ico[6 + 16 * i as usize..][..16];
        let (size, at) = (u32::from_le_bytes(entry[8..12].try_into().unwrap()) as usize, u32::from_le_bytes(entry[12..].try_into().unwrap()) as usize);
        add(3, i + 1, &ico[at..at + size]);
        group.extend(&entry[..12]);
        group.extend((i + 1).to_le_bytes());
    }
    add(14, 1, &group);
    add(24, 1, manifest);
    add(16, 1, &version());
    out
}

/// « 0.5.12 »
fn number() -> String {
    let props = fs::read_to_string(PROPS).expect("Directory.Build.props");
    between(&props, "<Version>", "</Version>").into()
}

fn version() -> Vec<u8> {
    let text = number();
    let part: Vec<u32> = text.split('.').map(|p| p.parse().unwrap_or(0)).collect();
    let (high, low) = (part[0] << 16 | part[1], part[2] << 16);
    let fixed: Vec<u8> = [0xFEEF04BD, 0x10000, high, low, high, low, 0x3F, 0, 0x40004, 1, 0, 0, 0].iter().flat_map(|v: &u32| v.to_le_bytes()).collect();
    let strings = [("CompanyName", "CROW"), ("FileDescription", "CROW"), ("FileVersion", &text), ("InternalName", "Crow"), ("OriginalFilename", "Crow.exe"), ("ProductName", "CROW"), ("ProductVersion", &text)].map(|(k, v)| {
        let v: Vec<u16> = v.encode_utf16().chain([0]).collect();
        node(k, v.len() as u16, 1, &v.iter().flat_map(|u| u.to_le_bytes()).collect::<Vec<_>>(), &[])
    });
    let info = node("StringFileInfo", 0, 1, &[], &[node("040C04B0", 0, 1, &[], &strings)]);
    let names = node("VarFileInfo", 0, 1, &[], &[node("Translation", 4, 0, &[0x0C, 4, 0xB0, 4], &[])]);
    node("VS_VERSION_INFO", fixed.len() as u16, 0, &fixed, &[info, names])
}

fn node(key: &str, length: u16, text: u16, value: &[u8], children: &[Vec<u8>]) -> Vec<u8> {
    let mut out = vec![0, 0];
    for v in [length, text].into_iter().chain(key.encode_utf16()).chain([0]) { out.extend(v.to_le_bytes()); }
    for part in [value].into_iter().chain(children.iter().map(Vec::as_slice)) {
        out.resize(out.len().next_multiple_of(4), 0);
        out.extend(part);
    }
    let size = (out.len() as u16).to_le_bytes();
    out[..2].copy_from_slice(&size);
    out
}
