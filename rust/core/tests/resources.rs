use crow_core::strings;

#[test]
fn app_name_is_read_from_resources() { assert_eq!(strings::APP_NAME, "CROW"); }

#[test]
fn placeholders_are_replaced_as_by_string_format() {
    assert_eq!(strings::format("{1} sur {0}, {{0}} {2}", &[&"a", &3]), "3 sur a, {0} {2}");
    assert_eq!(strings::format("{0}", &[&"{1}"]), "{1}"); // ce qui est inséré n'est pas relu
    // Le jour où un texte emploie « {0:0.#} », `format` est à compléter.
    let xml = include_str!("../../../src/Crow/Resources/Strings.resx");
    assert!(!(0..10).any(|i| xml.contains(&format!("{{{i}:"))));
}

#[test]
fn access_keys_of_wpf_do_not_show() {
    assert_eq!(strings::UPDATE_LOOK, "Chercher une nouvelle version");
    // Le jour où un texte a besoin d'un vrai « _ », `entries` est à revoir.
    let xml = include_str!("../../../src/Crow/Resources/Strings.resx");
    assert!(xml.split("<value>").skip(1).all(|v| { let v = v.split("</value>").next().unwrap(); v.matches('_').count() <= 1 && v.find('_').is_none_or(|i| v[i + 1..].starts_with(char::is_alphabetic)) }));
}
