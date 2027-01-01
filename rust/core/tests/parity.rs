//! Quinze projets écrits et dessinés par la version C# : `.wpf.png` par WPF, `.core.png` par son rendu Skia de Linux.
//! Refaits par `spikes/SkiaReference`, puis `rust/tools/Reference dessine`.
use crow_core::{project, render::finished, *};
use std::{fs, path::Path};

/// Écart admis sur une couleur, au pixel près ou sur un de ses huit voisins : tolérance de P-07.
const TOLERANCE: i32 = 48;

fn apart(a: u32, b: u32) -> i32 { (0..4).map(|i| ((a >> (8 * i) & 255) as i32 - (b >> (8 * i) & 255) as i32).abs()).max().unwrap() }
/// Part de pixels différents, et part hors tolérance.
fn compare(a: &Bitmap, b: &Bitmap) -> (f64, f64) {
    assert_eq!((a.width(), a.height()), (b.width(), b.height()));
    let (w, h, pa, pb) = (a.width(), a.height(), a.pixels(), b.pixels());
    let near = |from: &[u32], to: &[u32], x: i32, y: i32| (-1..=1).flat_map(|j| (-1..=1).map(move |i| (x + i, y + j))).filter(|(x, y)| (0..w).contains(x) && (0..h).contains(y)).any(|(i, j)| apart(from[(y * w + x) as usize], to[(j * w + i) as usize]) <= TOLERANCE);
    let (mut different, mut out) = (0, 0);
    for y in 0..h { for x in 0..w {
        let i = (y * w + x) as usize;
        if pa[i] == pb[i] { continue; }
        different += 1;
        if apart(pa[i], pb[i]) > TOLERANCE && !(near(&pa, &pb, x, y) && near(&pb, &pa, x, y)) { out += 1; }
    } }
    (different as f64 / pa.len() as f64, out as f64 / pa.len() as f64)
}

/// `CROW_PARITE` : dossier où écrire chaque projet et son image, pour que le C# les relise (`rust/tools/Reference relit`).
#[test]
fn every_scene_of_the_first_version_looks_the_same() {
    let folder = Path::new(env!("CARGO_MANIFEST_DIR")).join("tests/reference");
    let mut names: Vec<String> = fs::read_dir(&folder).unwrap().filter_map(|f| Some(f.unwrap().file_name().to_str()?.strip_suffix(".crow")?.to_owned())).collect();
    names.sort();
    assert_eq!(names.len(), 15);
    let mut wrong = vec![];
    for name in names {
        let project = project::read(&folder.join(format!("{name}.crow"))).unwrap();
        let image = finished(&project.document, &project.image);
        if let Some(to) = std::env::var_os("CROW_PARITE") {
            let to = Path::new(&to);
            project::write(&to.join(format!("{name}.crow")), &project.document, &project.image, &project.png).unwrap();
            fs::write(to.join(format!("{name}.png")), export::png(&image)).unwrap();
        }
        let text = ["04", "05", "07", "13", "15"].iter().any(|n| name.starts_with(n)); // les polices de Windows
        if text && !cfg!(windows) { continue; }
        for kind in ["core", "wpf"] {
            if name.starts_with("15") && kind == "core" { continue; } // l'italique suit WPF, dont la version de Linux s'écarte (P-07)
            let (different, out) = compare(&image, &Bitmap::decode_png(&fs::read(folder.join(format!("{name}.{kind}.png"))).unwrap(), 4000, 16_000_000).unwrap());
            println!("{name:<14} {kind} : {:7.3} % différents, {:.4} % hors tolérance", different * 100.0, out * 100.0);
            if out > 0.001 || (name.starts_with("08") || name.starts_with("14")) && different > 0.0 { wrong.push(format!("{name} {kind}")); } // masques et effets : aucun pixel
        }
    }
    assert!(wrong.is_empty(), "{wrong:?}");
}
