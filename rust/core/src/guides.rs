//! Guides d'étapes (CAP-20) : les captures qui portent le même identifiant, dans l'ordre de leur numéro.
use crate::{Annotation, Bitmap, Color, Document, Guid, GuideStep, Moment, Result, ShapeKind, Style, export, geom::vec2, project, recent, shots::StepShot, strings};
use std::path::{Path, PathBuf};

/// Ce que dit une étape.
pub fn text_of(shot: &StepShot) -> String {
    match &shot.target {
        None => if shot.right { strings::GUIDE_RIGHT_HERE } else { strings::GUIDE_CLICK_HERE }.into(),
        Some(target) => strings::format(if shot.right { strings::GUIDE_RIGHT } else { strings::GUIDE_CLICK }, &[target]),
    }
}
fn step_name(number: usize) -> String { strings::format(strings::GUIDE_STEP_NAME, &[&number]) }

/// Captures de ce guide. Lit tous les projets du dossier : hors du fil d'interface.
pub fn find(folder: &Path, id: Guid) -> Vec<(PathBuf, GuideStep)> {
    let mut steps: Vec<(PathBuf, GuideStep)> = recent::all(folder, None)
        .into_iter()
        .filter_map(|file| {
            let step = project::document(&file.path).ok()?.guide?; // une capture abîmée n'empêche pas les autres
            (step.id == id).then_some((file.path, step))
        })
        .collect();
    steps.sort_by_cached_key(|(path, step)| (step.number, path.to_string_lossy().to_uppercase()));
    steps.truncate(GuideStep::MAX_STEPS as usize); // au-delà, leur nouveau numéro rendrait les captures illisibles
    steps
}

/// Capture d'une étape : le clic y est entouré, d'un cercle que l'éditeur peut déplacer ou supprimer.
pub fn document(shot: &StepShot, taken: Moment, step: GuideStep) -> Document {
    let reach = vec2(24.0, 24.0);
    let style = Style { shadow: true, ..Style::new(Color::rgb(0xFF, 0xB0, 0x00), 6.0) };
    let ring = Annotation::shape(ShapeKind::Ellipse, shot.at - reach, shot.at + reach, style);
    Document { guide: Some(GuideStep { text: text_of(shot), ..step }), ..Document::of(&shot.image, taken, Some(ring)) }
}

/// Chaque fin de ligne, quelle qu'elle soit, remplacée.
fn line_ends(text: &str, with: &str) -> String { text.replace("\r\n", "\n").replace(['\n', '\r', '\u{c}', '\u{85}', '\u{2028}', '\u{2029}'], with) }

/// Comme `WebUtility.HtmlEncode`.
fn html(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    for c in text.chars() {
        match c {
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '"' => out.push_str("&quot;"),
            '\'' => out.push_str("&#39;"),
            '&' => out.push_str("&amp;"),
            '\u{a0}'..='\u{ff}' | '\u{10000}'.. => out.push_str(&format!("&#{};", c as u32)),
            _ => out.push(c),
        }
    }
    line_ends(&out, "<br>")
}

fn base64(bytes: &[u8], out: &mut String) {
    const DIGITS: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    for group in bytes.chunks(3) {
        let n = group.iter().enumerate().fold(0u32, |n, (i, b)| n | (*b as u32) << (16 - 8 * i));
        for i in 0..4 { out.push(if i <= group.len() { DIGITS[(n >> (18 - 6 * i) & 63) as usize] as char } else { '=' }); }
    }
}

/// Page unique, images comprises : elle s'envoie et s'ouvre sans rien d'autre. `steps` : texte et image de chacune.
pub fn write_html(path: &Path, title: &str, steps: &[(String, Bitmap)]) -> Result<()> {
    let title = html(title);
    let mut page = format!(
        r#"<!DOCTYPE html>
<html lang="fr">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{title}</title>
<style>
:root {{ color-scheme: light dark; --fond: #f6f7f9; --texte: #15181e; --carte: #fff; }}
@media (prefers-color-scheme: dark) {{ :root {{ --fond: #15181e; --texte: #f6f7f9; --carte: #242830; }} }}
body {{ margin: 0; background: var(--fond); color: var(--texte); font: 17px/1.5 "Segoe UI", system-ui, sans-serif; }}
main {{ max-width: 960px; margin: 0 auto; padding: 32px 20px; }}
h1 {{ font-size: 30px; line-height: 1.2; overflow-wrap: anywhere; }}
ol {{ list-style: none; margin: 0; padding: 0; }}
li {{ background: var(--carte); border-radius: 10px; padding: 20px; margin: 0 0 24px; break-inside: avoid; }}
li p {{ display: flex; gap: 14px; margin: 0 0 16px; }}
li p b {{ flex: none; width: 32px; height: 32px; border-radius: 50%; background: #ffb000; color: #15181e; text-align: center; line-height: 32px; }}
li p span {{ min-width: 0; overflow-wrap: anywhere; }}
img {{ display: block; max-width: 100%; height: auto; margin: 0 auto; border-radius: 4px; }}
</style>
</head>
<body>
<main>
<h1>{title}</h1>
<ol>
"#
    );
    for (number, (text, image)) in (1..).zip(steps) {
        page.push_str(&format!(r#"<li><p><b>{number}</b><span>{}</span></p><img alt="{}" width="{}" height="{}" src="data:image/png;base64,"#, html(text), html(&step_name(number)), image.width(), image.height()));
        base64(&export::png(image), &mut page);
        page.push_str("\"></li>\n");
    }
    page.push_str("</ol>\n</main>\n</body>\n</html>\n");
    export::write(path, page.as_bytes())
}

/// Un nom de bouton peut contenir des signes que Markdown prendrait pour de la mise en forme.
fn plain(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    for c in text.chars() {
        if "\\`*_[]<>#|".contains(c) { out.push('\\'); }
        out.push(c);
    }
    out
}

/// Comme `Uri.EscapeDataString`.
fn escaped(text: &str) -> String {
    text.bytes().map(|b| if b.is_ascii_alphanumeric() || b"-_.~".contains(&b) { (b as char).to_string() } else { format!("%{b:02X}") }).collect()
}

/// Texte, et les images dans un dossier du même nom, posé à côté.
pub fn write_markdown(path: &Path, title: &str, steps: &[(String, Bitmap)]) -> Result<()> {
    let name = format!("{}-images", path.file_stem().map(|s| s.to_string_lossy()).unwrap_or_default());
    let folder = path.with_file_name(&name);
    std::fs::create_dir_all(&folder)?;
    let mut page = format!("# {}\n", plain(&line_ends(title, " ")));
    for (number, (text, image)) in (1..).zip(steps) {
        let (file, heading) = (format!("etape-{number:02}.png"), step_name(number));
        export::write(&folder.join(&file), &export::png(image))?;
        page.push_str(&format!("\n## {heading}\n\n{}\n\n![{heading}]({}/{file})\n", line_ends(&plain(text), "  \n"), escaped(&name)));
    }
    export::write(path, page.as_bytes())
}
