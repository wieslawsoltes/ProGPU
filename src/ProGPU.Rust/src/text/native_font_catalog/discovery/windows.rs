//! Windows Desktop directory inventory from the original narrow CRT environment.

use super::*;
use progpu_windows_path::Error as PathError;

pub(super) fn path_error(error: PathError) -> NativeCatalogError {
    match error {
        PathError::Capacity => NativeCatalogError::OutOfMemory,
        PathError::InvalidLength | PathError::Conversion(_) => NativeCatalogError::Filesystem,
    }
}

pub(super) fn system_directory_bytes(
    codec: &dyn NativeCatalogPathCodec,
) -> Result<Vec<Vec<u8>>, NativeCatalogError> {
    let mut directories = reserved(2)?;
    for (variable, suffix) in [
        (c"WINDIR", "Fonts"),
        (c"LOCALAPPDATA", "Microsoft/Windows/Fonts"),
    ] {
        let Some(root) = progpu_windows_path::narrow_environment(variable).map_err(path_error)?
        else {
            continue;
        };
        let path = codec.decode_native_path(&root)?.join(suffix);
        let bytes = codec.encode_native_path(&path)?;
        if !bytes.is_empty() && !directories.contains(&bytes) {
            directories.push(bytes);
        }
    }
    Ok(directories)
}
