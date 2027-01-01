//! Glisse un fichier vers une autre application.
use super::hwnd;
use crate::names::TEST;
use crow_core::log;
use std::path::Path;
use windows::{Win32::{System::{Com::IDataObject, Ole::*}, UI::{Input::KeyboardAndMouse::*, Shell::*}}, core::{HSTRING, Result}};

/// Jusqu'au dépôt : le fil d'interface attend. Faux si rien n'a pris le fichier.
pub fn file(window: isize, path: &Path) -> bool {
    if let Some(t) = &*TEST { return std::fs::write(t.join("glisser.txt"), path.to_string_lossy().as_bytes()).is_ok(); } // la souris est celle de l'utilisateur
    if unsafe { (GetAsyncKeyState(VK_LBUTTON.0 as i32) | GetAsyncKeyState(VK_RBUTTON.0 as i32)) >= 0 } { return false; } // relâché pendant la lecture du fichier : il tomberait n'importe où
    (|| -> Result<bool> { unsafe { Ok(SHDoDragDrop(Some(hwnd(window)), &data(path)?, None::<&IDropSource>, DROPEFFECT_COPY)? != DROPEFFECT_NONE) } })().unwrap_or_else(|e| { log::error("Glisser", &e); false })
}

/// Ce que l'Explorateur donnerait pour ce fichier.
fn data(path: &Path) -> Result<IDataObject> { unsafe { SHCreateItemFromParsingName::<_, _, IShellItem>(&HSTRING::from(path.as_os_str()), None)?.BindToHandler(None, &BHID_DataObject) } }

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_dragged_file_is_given_as_the_explorer_does() {
        super::super::shell::start();
        let path = std::env::current_exe().unwrap();
        unsafe {
            let given: IShellItemArray = SHCreateShellItemArrayFromDataObject(&data(&path).unwrap()).unwrap();
            assert_eq!(given.GetCount().unwrap(), 1);
            let name = given.GetItemAt(0).unwrap().GetDisplayName(SIGDN_FILESYSPATH).unwrap().to_string().unwrap();
            assert_eq!(name.to_lowercase(), path.to_string_lossy().to_lowercase());
        }
        assert!(data(Path::new(r"C:\absent\rien.png")).is_err());
    }
}
