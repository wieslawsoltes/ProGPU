//! Original all-or-nothing metadata discovery and platform directory inventory.
use super::*;
use std::{borrow::Cow, collections::HashSet, ffi::OsStr, fs, io, path::Component};
/// Exact host conversion used by original filesystem::path::string(). Native
/// Unix paths use their original bytes. Windows narrow names depend on the host
/// code page; a caller can supply that actual producer without UTF-8 inference.
pub trait NativeCatalogPathEncoder {
    /// Encode the actual platform path using the original narrow conversion.
    fn encode_native_path(&self, path: &Path) -> Result<Vec<u8>, NativeCatalogError>;
}
/// One host's original narrow-path conversion in both directions. The catalog
/// freezes the conversion for its discovery generation before concurrent use.
pub trait NativeCatalogPathCodec: NativeCatalogPathEncoder {
    /// Reconstruct the path that native filesystem operations see from these bytes.
    fn decode_native_path(&self, bytes: &[u8]) -> Result<PathBuf, NativeCatalogError>;
}
struct PlatformPathCodec;
impl NativeCatalogPathEncoder for PlatformPathCodec {
    fn encode_native_path(&self, path: &Path) -> Result<Vec<u8>, NativeCatalogError> {
        let bytes = path.as_os_str().as_encoded_bytes();
        if cfg!(windows) && !bytes.is_ascii() {
            return Err(NativeCatalogError::Filesystem);
        }
        let mut result = reserved(bytes.len())?;
        result.extend_from_slice(bytes);
        Ok(result)
    }
}
impl NativeCatalogPathCodec for PlatformPathCodec {
    fn decode_native_path(&self, bytes: &[u8]) -> Result<PathBuf, NativeCatalogError> {
        #[cfg(unix)]
        let native = {
            use std::os::unix::ffi::OsStrExt;
            OsStr::from_bytes(bytes)
        };
        #[cfg(not(unix))]
        let native = {
            if cfg!(windows) && !bytes.is_ascii() {
                return Err(NativeCatalogError::Filesystem);
            }
            OsStr::new(std::str::from_utf8(bytes).map_err(|_| NativeCatalogError::Filesystem)?)
        };
        Ok(PathBuf::from(native))
    }
}
fn absolute(path: &Path) -> Result<PathBuf, NativeCatalogError> {
    let path = std::path::absolute(path).map_err(|_| NativeCatalogError::Filesystem)?;
    let mut result = PathBuf::new();
    for component in path.components() {
        match component {
            Component::CurDir => {}
            Component::ParentDir => {
                result.pop();
            }
            other => result.push(other),
        }
    }
    Ok(result)
}
fn font_extension(
    path: &Path,
    codec: Option<&dyn NativeCatalogPathCodec>,
) -> Result<bool, NativeCatalogError> {
    let Some(extension) = path.extension() else {
        return Ok(false);
    };
    if let Some(codec) = codec {
        let mut suffix = OsStr::new(".").to_os_string();
        suffix.push(extension);
        let narrow = codec.encode_native_path(Path::new(&suffix))?;
        Ok(equal(&narrow, b".ttf") || equal(&narrow, b".ttc") || equal(&narrow, b".otf"))
    } else {
        let value = extension.as_encoded_bytes();
        Ok(equal(value, b"ttf") || equal(value, b"ttc") || equal(value, b"otf"))
    }
}
fn decoded(font: &SfntFace, name: u16) -> Result<Option<Vec<u8>>, NativeCatalogError> {
    match font.native_name(name) {
        Ok(value) => Ok(value.map(String::into_bytes)),
        Err(FontError::Capacity) => Err(NativeCatalogError::OutOfMemory),
        Err(_) => Ok(None),
    }
}
fn read_entries(
    path: &Path,
    encoder: &dyn NativeCatalogPathEncoder,
    codec: Option<&dyn NativeCatalogPathCodec>,
    measured: &mut NativeCatalogScanMetrics,
) -> Result<Vec<Entry>, NativeCatalogError> {
    let mut reader = reader::Reader::open(path, Some(&mut measured.bytes_read))?;
    let offsets = reader.face_offsets()?;
    let source_path: Arc<[u8]> = encoder.encode_native_path(path)?.into();
    let fallback = encoder.encode_native_path(Path::new(
        path.file_stem().unwrap_or_else(|| OsStr::new("")),
    ))?;
    let mut entries = reserved(offsets.len())?;
    for (index, offset) in offsets.into_iter().enumerate() {
        let font = reader.compact(
            offset,
            &[Tag::new(*b"name"), Tag::new(*b"OS/2"), Tag::new(*b"head")],
        )?;
        let family = if let Some(name) = decoded(&font, 16)? {
            name
        } else if let Some(name) = decoded(&font, 1)? {
            name
        } else {
            let mut name = reserved(fallback.len())?;
            name.extend_from_slice(&fallback);
            name
        };
        let full = if let Some(name) = decoded(&font, 4)? {
            name
        } else {
            let mut name = reserved(family.len())?;
            name.extend_from_slice(&family);
            name
        };
        let style = font.native_face_style();
        entries.push(Entry {
            info: NativeCatalogFaceInfo {
                full_name: full.into(),
                family_identity: hash_normalized(&family),
                family_name: family.into(),
                source_path: source_path.clone(),
                file_path: path.to_owned(),
                identity: face_identity(&source_path, index as u32),
                face_index: index as u32,
                weight: style.weight,
                width: style.width as u8,
                slant: if style.italic {
                    NativeFontProviderSlant::Italic
                } else {
                    NativeFontProviderSlant::Normal
                },
            },
            selected_path: SelectedPath::Discovered,
        });
    }
    if let Some(codec) = codec {
        let selected = match codec.decode_native_path(&source_path) {
            Ok(selected) if selected.as_os_str() == path.as_os_str() => SelectedPath::Discovered,
            Ok(selected) => SelectedPath::Narrow(Arc::from(selected.into_boxed_path())),
            Err(NativeCatalogError::OutOfMemory) => return Err(NativeCatalogError::OutOfMemory),
            Err(error) => SelectedPath::Unavailable(error),
        };
        for entry in &mut entries {
            entry.selected_path = selected.clone();
        }
    }
    Ok(entries)
}
impl NativeSystemFontCatalog {
    /// Original ordered directories, including per-user Windows and Android
    /// roots. No host filesystem scan occurs until explicit discovery is called.
    pub fn system_font_directories() -> Vec<PathBuf> {
        let mut paths = Vec::new();
        let mut add = |path: PathBuf| {
            if !path.as_os_str().is_empty()
                && !paths
                    .iter()
                    .any(|existing: &PathBuf| existing.as_os_str() == path.as_os_str())
            {
                paths.push(path);
            }
        };
        let environment = |name: &str, suffix: &str| {
            std::env::var_os(name)
                .filter(|v| !v.is_empty())
                .map(|v| PathBuf::from(v).join(suffix))
        };
        if cfg!(target_vendor = "apple") {
            for path in [
                "/System/Library/Fonts",
                "/System/Library/Fonts/Supplemental",
                "/Library/Fonts",
            ] {
                add(path.into());
            }
            if let Some(path) = environment("HOME", "Library/Fonts") {
                add(path);
            }
        } else if cfg!(windows) {
            if let Some(path) = environment("WINDIR", "Fonts") {
                add(path);
            }
            if let Some(path) = environment("LOCALAPPDATA", "Microsoft/Windows/Fonts") {
                add(path);
            }
        } else if cfg!(target_os = "android") {
            for path in ["/system/fonts", "/product/fonts", "/vendor/fonts"] {
                add(path.into());
            }
        } else if cfg!(target_os = "linux") {
            add("/usr/share/fonts".into());
            add("/usr/local/share/fonts".into());
            if let Some(path) = environment("HOME", ".fonts") {
                add(path);
            }
            if let Some(path) = environment("HOME", ".local/share/fonts") {
                add(path);
            }
            if let Some(path) = environment("XDG_DATA_HOME", "fonts") {
                add(path);
            }
        }
        paths
    }
    pub fn discover_system_fonts(
        &mut self,
    ) -> Result<NativeCatalogScanMetrics, NativeCatalogScanError> {
        let paths = Self::system_font_directories();
        let mut views = reserved(paths.len()).map_err(|error| NativeCatalogScanError {
            error,
            metrics: NativeCatalogScanMetrics::default(),
        })?;
        views.extend(paths.iter().map(PathBuf::as_path));
        self.discover_fonts(&views)
    }
    /// Discover the original system directories using a host's actual narrow
    /// path conversion for directory arguments, metadata and selected files.
    pub fn discover_system_fonts_with_path_codec(
        &mut self,
        codec: &dyn NativeCatalogPathCodec,
    ) -> Result<NativeCatalogScanMetrics, NativeCatalogScanError> {
        let error = |error| NativeCatalogScanError {
            error,
            metrics: NativeCatalogScanMetrics::default(),
        };
        let paths = Self::system_font_directories();
        let mut encoded = reserved(paths.len()).map_err(error)?;
        for path in paths {
            let bytes = codec.encode_native_path(&path).map_err(error)?;
            if !bytes.is_empty() && !encoded.contains(&bytes) {
                encoded.push(bytes);
            }
        }
        let mut views = reserved(encoded.len()).map_err(error)?;
        views.extend(encoded.iter().map(Vec::as_slice));
        self.discover_fonts_with_path_codec(&views, codec)
    }
    /// Publish a complete replacement only after every discovered file and final
    /// sort. Unreadable/malformed files are skipped; OOM retains the old catalog.
    /// Recursive iteration follows directory entries but never directory symlinks.
    pub fn discover_fonts(
        &mut self,
        directories: &[&Path],
    ) -> Result<NativeCatalogScanMetrics, NativeCatalogScanError> {
        self.discover_fonts_with_path_encoder(directories, &PlatformPathCodec)
    }
    /// Discover from native Unix path bytes or ASCII Windows directory names.
    /// Windows callers with other native narrow paths supply their actual codec.
    pub fn discover_fonts_bytes(
        &mut self,
        directories: &[&[u8]],
    ) -> Result<NativeCatalogScanMetrics, NativeCatalogScanError> {
        self.discover_fonts_with_path_codec(directories, &PlatformPathCodec)
    }
    /// Discover from OS-native paths with caller-selected narrow metadata bytes.
    pub fn discover_fonts_with_path_encoder(
        &mut self,
        directories: &[&Path],
        encoder: &impl NativeCatalogPathEncoder,
    ) -> Result<NativeCatalogScanMetrics, NativeCatalogScanError> {
        let roots = directories.iter().map(|&path| Ok(Cow::Borrowed(path)));
        self.discover_roots(roots, encoder, None)
    }
    /// Discover from the native narrow directory bytes. A selected file and
    /// its lazy cmap subsequently use the path decoded from its published bytes.
    pub fn discover_fonts_with_path_codec(
        &mut self,
        directories: &[&[u8]],
        codec: &dyn NativeCatalogPathCodec,
    ) -> Result<NativeCatalogScanMetrics, NativeCatalogScanError> {
        let roots = directories
            .iter()
            .filter(|bytes| !bytes.is_empty())
            .map(|&bytes| codec.decode_native_path(bytes).map(Cow::Owned));
        self.discover_roots(roots, codec, Some(codec))
    }
    fn discover_roots<'a>(
        &mut self,
        roots: impl Iterator<Item = Result<Cow<'a, Path>, NativeCatalogError>>,
        encoder: &dyn NativeCatalogPathEncoder,
        codec: Option<&dyn NativeCatalogPathCodec>,
    ) -> Result<NativeCatalogScanMetrics, NativeCatalogScanError> {
        let mut metrics = NativeCatalogScanMetrics::default();
        let result = discover(roots, encoder, codec, &mut metrics).and_then(|entries| {
            if entries.len() > u32::MAX as usize {
                return Err(NativeCatalogError::OutOfMemory);
            }
            let mut cmaps = reserved(entries.len())?;
            cmaps.resize_with(entries.len(), CharacterMap::default);
            metrics.face_count = entries.len() as u32;
            self.entries = entries;
            *self
                .cache
                .get_mut()
                .unwrap_or_else(std::sync::PoisonError::into_inner) = Cache {
                cmaps,
                ..Cache::default()
            };
            Ok(())
        });
        result
            .map(|()| metrics)
            .map_err(|error| NativeCatalogScanError { error, metrics })
    }
}
fn discover<'a>(
    directories: impl Iterator<Item = Result<Cow<'a, Path>, NativeCatalogError>>,
    encoder: &dyn NativeCatalogPathEncoder,
    codec: Option<&dyn NativeCatalogPathCodec>,
    metrics: &mut NativeCatalogScanMetrics,
) -> Result<Vec<Entry>, NativeCatalogError> {
    let mut discovered = Vec::new();
    let mut visited = HashSet::new();
    for root in directories {
        let root = root?;
        if root.as_os_str().is_empty() || !root.is_dir() {
            continue;
        }
        metrics.directory_count = metrics.directory_count.wrapping_add(1);
        let Ok(directory) = fs::read_dir(root.as_ref()) else {
            continue;
        };
        let mut stack = reserved(1)?;
        stack.push(directory);
        while let Some(iterator) = stack.last_mut() {
            let Some(next) = iterator.next() else {
                stack.pop();
                continue;
            };
            let entry = match next {
                Ok(entry) => entry,
                Err(error) if error.kind() == io::ErrorKind::PermissionDenied => continue,
                Err(_) => break,
            };
            let Ok(kind) = entry.file_type() else {
                continue;
            };
            let path = entry.path();
            let regular = kind.is_file()
                || (kind.is_symlink() && fs::metadata(&path).is_ok_and(|m| m.is_file()));
            if regular && font_extension(&path, codec)? {
                let Ok(path) = absolute(&path) else {
                    metrics.skipped_file_count = metrics.skipped_file_count.wrapping_add(1);
                    continue;
                };
                let mut key = match encoder.encode_native_path(&path) {
                    Ok(bytes) => bytes,
                    Err(error) if error == NativeCatalogError::OutOfMemory || codec.is_some() => {
                        return Err(error);
                    }
                    Err(_) => {
                        metrics.skipped_file_count = metrics.skipped_file_count.wrapping_add(1);
                        continue;
                    }
                };
                if cfg!(target_vendor = "apple") || cfg!(windows) {
                    key.iter_mut().for_each(|byte| *byte = folded(*byte));
                }
                visited
                    .try_reserve(1)
                    .map_err(|_| NativeCatalogError::OutOfMemory)?;
                if visited.insert(key) {
                    metrics.file_count = metrics.file_count.wrapping_add(1);
                    match read_entries(&path, encoder, codec, metrics) {
                        Ok(mut entries) => {
                            discovered
                                .try_reserve(entries.len())
                                .map_err(|_| NativeCatalogError::OutOfMemory)?;
                            discovered.append(&mut entries);
                        }
                        Err(NativeCatalogError::OutOfMemory) => {
                            return Err(NativeCatalogError::OutOfMemory);
                        }
                        Err(_) => {
                            metrics.skipped_file_count = metrics.skipped_file_count.wrapping_add(1)
                        }
                    }
                }
            }
            if kind.is_dir() {
                match fs::read_dir(path) {
                    Ok(child) => {
                        stack
                            .try_reserve(1)
                            .map_err(|_| NativeCatalogError::OutOfMemory)?;
                        stack.push(child);
                    }
                    Err(error) if error.kind() == io::ErrorKind::PermissionDenied => {}
                    Err(_) => break,
                }
            }
        }
    }
    discovered.sort_unstable_by(|left, right| {
        let (left, right) = (&left.info, &right.info);
        left.full_name
            .iter()
            .copied()
            .map(folded)
            .cmp(right.full_name.iter().copied().map(folded))
            .then_with(|| left.source_path.cmp(&right.source_path))
            .then_with(|| left.face_index.cmp(&right.face_index))
    });
    Ok(discovered)
}
