// Keep the classic model, match/restore engine and protected favorites in one
// place. These are the only pulse_ui services those modules use.
extern crate self as pulse_ui;

use std::{collections::BTreeMap, fs, io, path::Path};

pub mod desktop;
pub mod native {
    pub use crate::desktop::executable;
}

pub type Assignments = BTreeMap<String, String>;

pub fn save(path: &Path, bytes: impl AsRef<[u8]>) -> io::Result<()> {
    use io::Write;
    let pending = path.with_added_extension(format!("{}.pending", std::process::id()));
    let mut file = fs::File::create_new(&pending)?;
    let result = (|| {
        file.write_all(bytes.as_ref())?;
        file.sync_all()?;
        drop(file);
        fs::rename(&pending, path)
    })();
    if result.is_err() {
        let _ = fs::remove_file(pending);
    }
    result
}

#[path = r"..\..\..\src"]
mod classic {
    pub mod favorites;
    pub mod project;
    pub mod restore;
}
pub use classic::{favorites, project, restore};
