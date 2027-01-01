//! Textes visibles, générés par `build.rs` depuis `src/Crow/Resources/Strings.resx` : `ExportH264` → [`EXPORT_H264`].
use std::fmt::Display;

include!(concat!(env!("OUT_DIR"), "/strings.rs"));

/// Remplace `{0}`, `{1}`… et `{{`, `}}`, comme `string.Format`. Aucun texte n'emploie de format (`{0:0.#}`) : un nombre
/// se met en forme avant, virgule française comprise. Un repère sans argument reste tel quel.
pub fn format(template: &str, args: &[&dyn Display]) -> String {
    let (mut out, mut rest) = (String::new(), template);
    while let Some(at) = rest.find(['{', '}']) {
        out.push_str(&rest[..at]);
        rest = &rest[at..];
        let place = rest.strip_prefix('{').and_then(|r| r.split_once('}')).and_then(|(n, after)| Some((args.get(n.parse::<usize>().ok()?)?, after)));
        if let Some((arg, after)) = place {
            out.push_str(&arg.to_string());
            rest = after;
        } else {
            out.push_str(&rest[..1]);
            rest = &rest[if rest.starts_with("{{") || rest.starts_with("}}") { 2 } else { 1 }..];
        }
    }
    out + rest
}
