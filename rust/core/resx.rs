// Lecture de `Strings.resx`, pour les `build.rs` de `core` et de `app`.
// Analyse XML écrite à la main : le fichier n'a que des `<data name="…"><value>…</value></data>`.

/// Nom et valeur de chaque texte. Le « _ » d'une touche d'accès de WPF, seul emploi de ce signe, est retiré : Slint l'afficherait.
fn entries(xml: &str) -> Vec<(&str, String)> {
    xml.split("<data ").skip(1).map(|data| {
        // Un texte vide s'écrit <value />.
        let value = data.split_once("</data>").expect("</data>").0;
        (between(data, "name=\"", "\""), if value.contains("<value />") || value.contains("<value/>") { String::new() } else { unescape(between(value, "<value>", "</value>")).replace('_', "") })
    }).collect()
}

fn between<'a>(text: &'a str, start: &str, end: &str) -> &'a str {
    text.split_once(start).and_then(|(_, rest)| rest.split_once(end)).expect("Strings.resx inattendu").0
}

fn unescape(text: &str) -> String {
    let mut parts = text.split('&');
    let mut out = parts.next().unwrap_or_default().to_owned();
    for part in parts {
        let (entity, rest) = part.split_once(';').expect("entité XML");
        out.push(match entity {
            "lt" => '<',
            "gt" => '>',
            "amp" => '&',
            "quot" => '"',
            "apos" => '\'',
            _ => {
                let number = entity.strip_prefix('#').expect("entité XML inconnue");
                let code = number.strip_prefix('x').map_or_else(|| number.parse(), |hex| u32::from_str_radix(hex, 16));
                char::from_u32(code.expect("entité XML")).expect("caractère")
            }
        });
        out.push_str(rest);
    }
    out
}
