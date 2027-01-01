//! Portails : ce qu'un bureau Wayland fait à la place des programmes, et la boîte de fichier de tous les bureaux. L'utilisateur peut être interrogé.
use super::{bus, shell};
use crow_core::{Bitmap, Fault, Result, document::MAX_SIDE, log};
use std::{collections::HashMap, path::{Path, PathBuf}, time::Duration};
use zbus::{MatchRule, blocking::{Connection, MessageIterator}, message::Type, zvariant::{DynamicType, OwnedValue, Value}};

pub(super) const DESKTOP: &str = "org.freedesktop.portal.Desktop";
pub(super) const OBJECT: &str = "/org/freedesktop/portal/desktop";
/// Le temps de répondre à la question du bureau.
pub(super) const PATIENCE: Option<Duration> = Some(Duration::from_secs(120));

pub type Options = HashMap<&'static str, Value<'static>>;
pub type Results = HashMap<String, OwnedValue>;

pub(super) fn failed(e: zbus::Error) -> Fault { log::error("Portail", &e); std::io::Error::other("portail").into() }
pub(super) fn silent() -> Fault { std::io::Error::other("réponse illisible").into() }

/// Une demande à laquelle le bureau répond plus tard. `None` : l'utilisateur a refusé. `body` y ajoute ce qui précède les options.
pub fn ask<B: zbus::export::serde::Serialize + DynamicType>(bus: &Connection, patience: Option<Duration>, on: &str, member: &str, mut options: Options, body: impl FnOnce(Options) -> B) -> Result<Option<Results>> {
    // La réponse est attendue avant la demande, à une adresse connue d'avance : elle ne peut pas passer inaperçue.
    let token = format!("crow{}", crow_core::Guid::new().to_string().replace('-', ""));
    let request = format!("{OBJECT}/request/{}/{token}", bus.unique_name().map(|n| n.trim_start_matches(':').replace('.', "_")).unwrap_or_default());
    options.insert("handle_token", token.into());
    let rule = MatchRule::builder().msg_type(Type::Signal).sender(DESKTOP).and_then(|r| r.interface("org.freedesktop.portal.Request")).and_then(|r| r.member("Response")).and_then(|r| r.path(request)).map_err(failed)?.build();
    let mut answers = MessageIterator::for_match_rule(rule, bus, None).map_err(failed)?;
    bus.call_method(Some(DESKTOP), OBJECT, Some(on), member, &body(options)).map_err(failed)?;
    let answer = match patience { Some(p) => bus::within(p, move || answers.next()).flatten(), None => answers.next() };
    let (code, results) = answer.ok_or_else(silent)?.map_err(failed)?.body().deserialize::<(u32, Results)>().map_err(failed)?;
    match code { 0 => Ok(Some(results)), 1 => Ok(None), _ => Err(silent()) }
}

/// L'image de tous les écrans. `None` : l'utilisateur a refusé.
pub fn shoot() -> Result<Option<Bitmap>> {
    let bus = Connection::session().map_err(failed)?;
    let results = ask(&bus, PATIENCE, "org.freedesktop.portal.Screenshot", "Screenshot", Options::from([("interactive", false.into())]), |o| ("", o));
    let _ = bus.close(); // ce qui attend encore une réponse s'arrête avec elle
    let Some(results) = results? else { return Ok(None) };
    let path = results.get("uri").and_then(|u| u.downcast_ref::<&str>().ok()).and_then(shell::path_of).ok_or_else(silent)?;
    let read = std::fs::read(&path);
    let _ = std::fs::remove_file(&path); // le bureau l'a écrite pour CROW, souvent dans les images de l'utilisateur
    let bytes = read?;
    Ok(Some(crow_core::picture_import::read(&bytes, MAX_SIDE)?))
}

/// Fichiers choisis, aucun si l'utilisateur renonce, et le filtre retenu. `Err` s'il n'y a pas de portail.
pub fn pick(owner: isize, save: Option<&str>, folder: Option<&Path>, many: bool, filters: &[(String, String)], chosen: usize) -> Result<(Vec<PathBuf>, usize)> {
    type Filter = (String, Vec<(u32, String)>);
    let all: Vec<Filter> = filters.iter().map(|(name, kinds)| (name.clone(), kinds.split(';').map(|k| (0, k.into())).collect())).collect();
    let mut options = Options::new();
    if let Some(f) = all.get(chosen) { options.insert("current_filter", Value::new(f.clone())); }
    if let Some(name) = save { options.insert("current_name", name.to_owned().into()); }
    if let Some(f) = folder { options.insert("current_folder", [f.as_os_str().as_encoded_bytes(), b"\0"].concat().into()); }
    options.insert("filters", Value::new(all.clone()));
    if many { options.insert("multiple", true.into()); }
    let bus = Connection::session().map_err(failed)?;
    let parent = if owner == 0 { String::new() } else { format!("x11:{owner:x}") };
    let results = ask(&bus, None, "org.freedesktop.portal.FileChooser", if save.is_some() { "SaveFile" } else { "OpenFile" }, options, |o| (parent, "", o));
    let _ = bus.close();
    let Some(results) = results? else { return Ok((vec![], chosen)) };
    let uris = results.get("uris").and_then(|u| Vec::<String>::try_from(u.try_clone().ok()?).ok()).unwrap_or_default();
    let used = results.get("current_filter").and_then(|f| Filter::try_from(f.try_clone().ok()?).ok()).and_then(|f| all.iter().position(|a| *a == f)).unwrap_or(chosen);
    Ok((uris.iter().filter_map(|u| shell::path_of(u)).collect(), used))
}
