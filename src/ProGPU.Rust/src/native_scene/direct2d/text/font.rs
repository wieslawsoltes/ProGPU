//! Provider-selected complete file and instance capture.
use super::*;
use crate::font::SfntFace;
use std::{cell::RefCell, collections::HashSet, fmt};

const MAXIMUM_FILES: usize = 16;
const MAXIMUM_KEY_BYTES: usize = 65_536;
const MAXIMUM_TOTAL_BYTES: usize = 64 * 1024 * 1024;
const MAXIMUM_AXES: usize = 65_535 + 5;

/// Original metadata of the font face selected by the provider.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Direct2dOriginalFontMetadata {
    /// Original source face type value.
    pub face_type: u32,
    /// Index of the selected face within the source collection.
    pub face_index: u32,
    /// Original font simulation flags.
    pub simulations: u32,
    /// Original integer symbol-font selector.
    pub symbol_font: i32,
    /// Number of glyphs in the selected face.
    pub glyph_count: u16,
}

/// One original variation-axis coordinate of the selected face.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dOriginalAxisValue {
    /// DirectWrite's little-endian tag word, retained in source order.
    pub tag: u32,
    /// Current coordinate in the source axis design units.
    pub value: f32,
}

/// Preserve the original interface-query HRESULT alongside its returned owner.
pub struct Direct2dSourceInterface<T: ?Sized> {
    /// Original HRESULT, including successful or failed provider queries.
    pub status: i32,
    /// Interface retained under its returned owner, when present.
    pub value: Option<Arc<T>>,
}

/// Explicit adapter over the selected source face. A Windows provider can
/// implement this using original DirectWrite interfaces and their own leases.
pub trait Direct2dSourceFontFace: Send + Sync {
    /// Return the stable canonical identity of the selected face.
    fn identity(&self) -> Direct2dResult<Arc<()>>;
    /// Query the selected face's original axis-value interface.
    fn query_axes(&self) -> Direct2dSourceInterface<dyn Direct2dSourceFontAxes>;
    /// Read metadata reported by the selected face.
    fn metadata(&self) -> Direct2dOriginalFontMetadata;
    /// Report the number of source files owned by the selected face.
    fn file_count(&self) -> Direct2dResult<usize>;
    /// Write the source file owners in provider order and return the reported count.
    fn files(
        &self,
        output: &mut [Option<Arc<dyn Direct2dSourceFontFile>>],
    ) -> Direct2dResult<usize>;

    /// Capture the ordinary original outline into the caller's geometry sink.
    /// This capability is independent of complete file and axis acquisition.
    fn glyph_run_outline(
        &self,
        _glyphs: Direct2dSourceOutlineGlyphs<'_>,
        _sink: &mut dyn Direct2dSourceOutlineSink,
    ) -> Direct2dResult<()> {
        Err(D::NotImplemented)
    }
}

/// Provider interface for the selected face's original variation state.
pub trait Direct2dSourceFontAxes: Send + Sync {
    /// Return the canonical identity associated with this axis interface.
    fn identity(&self) -> Direct2dResult<Arc<()>>;
    /// Report the size of the original axis-value inventory.
    fn value_count(&self) -> usize;
    /// Report the provider's original variation flag.
    fn has_variations(&self) -> bool;
    /// Return the original status. The capture checks exact success and count.
    fn read_values(&self, output: &mut [Direct2dOriginalAxisValue]) -> i32;
}

/// Provider-selected font file with its reference key and loader.
pub trait Direct2dSourceFontFile: Send + Sync {
    /// Borrow the original key identifying this file to its loader.
    fn reference_key(&self) -> Direct2dResult<&[u8]>;
    /// Acquire the loader associated with this source file.
    fn loader(&self) -> Direct2dResult<Arc<dyn Direct2dSourceFontLoader>>;
}

/// Provider that opens font streams from the original file reference key.
pub trait Direct2dSourceFontLoader: Send + Sync {
    /// Open the stream associated with the selected source key.
    fn open(&self, key: &[u8]) -> Direct2dResult<Arc<dyn Direct2dSourceFontStream>>;
}

/// Provider of original font file bytes.
pub trait Direct2dSourceFontStream: Send + Sync {
    /// Return the complete byte extent of the original file stream.
    fn byte_len(&self) -> Direct2dResult<u64>;
    /// Snapshot the original offset-zero fragment of exactly this extent.
    /// The provider releases its fragment lease before returning.
    fn read_file(&self, output: &mut [u8]) -> Direct2dResult<()>;
}

#[derive(Debug)]
struct AxisValues {
    has_variations: bool,
    values: Vec<Direct2dOriginalAxisValue>,
}

/// Owned snapshot of the selected provider face, axis state, and original file bytes.
pub struct Direct2dOriginalFont {
    face: Arc<dyn Direct2dSourceFontFace>,
    metadata: Direct2dOriginalFontMetadata,
    axes: Option<AxisValues>,
    files: Vec<Arc<[u8]>>,
}

impl fmt::Debug for Direct2dOriginalFont {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("Direct2dOriginalFont")
            .field("metadata", &self.metadata)
            .field("axes", &self.axes)
            .field("file_count", &self.files.len())
            .finish_non_exhaustive()
    }
}

struct CaptureIdentity {
    face: *const (),
    canonical: Option<Arc<()>>,
}

thread_local! {
    static CAPTURES: RefCell<Vec<CaptureIdentity>> = const { RefCell::new(Vec::new()) };
}

struct CaptureScope;

impl CaptureScope {
    fn new(face: &Arc<dyn Direct2dSourceFontFace>) -> Direct2dResult<Self> {
        let face = Arc::as_ptr(face).cast::<()>();
        CAPTURES.with(|active| {
            let mut active = active.borrow_mut();
            if active.iter().any(|current| current.face == face) {
                return Err(D::WrongState);
            }
            active.try_reserve(1).map_err(|_| D::OutOfMemory)?;
            active.push(CaptureIdentity {
                face,
                canonical: None,
            });
            Ok(Self)
        })
    }

    fn set_identity(&self, identity: Arc<()>) -> Direct2dResult<()> {
        CAPTURES.with(|active| {
            let mut active = active.borrow_mut();
            let (current, older) = active.split_last_mut().ok_or(D::WrongState)?;
            if older.iter().any(|value| {
                value
                    .canonical
                    .as_ref()
                    .is_some_and(|owner| Arc::ptr_eq(owner, &identity))
            }) {
                return Err(D::WrongState);
            }
            current.canonical = Some(identity);
            Ok(())
        })
    }
}

impl Drop for CaptureScope {
    fn drop(&mut self) {
        CAPTURES.with(|active| {
            active.borrow_mut().pop();
        });
    }
}

impl Direct2dOriginalFont {
    /// Own the actual complete files in the exact provider order and retain the
    /// selected source face separately from its byte/index identity.
    pub fn capture(face: Arc<dyn Direct2dSourceFontFace>) -> Direct2dResult<Arc<Self>> {
        let scope = CaptureScope::new(&face)?;
        let query = face.query_axes();
        let axes = if query.status == D::NoInterface.hresult() {
            if query.value.is_some() {
                return Err(D::InvalidArgument);
            }
            None
        } else {
            if query.status < 0 {
                return Err(D::Provider(query.status));
            }
            let axis_face = query
                .value
                .filter(|_| query.status == 0)
                .ok_or(D::Pointer)?;
            let identity = face.identity()?;
            if !Arc::ptr_eq(&identity, &axis_face.identity()?) {
                return Err(D::InvalidArgument);
            }
            scope.set_identity(identity.clone())?;
            let first = read_axes(axis_face.as_ref())?;
            Some((axis_face, identity, first))
        };
        let metadata = face.metadata();
        let count = face.file_count()?;
        if count == 0 || count > MAXIMUM_FILES {
            return Err(D::InvalidArgument);
        }
        // Keep every acquired file lease even if the acquisition itself fails.
        let mut sources = std::array::from_fn::<_, MAXIMUM_FILES, _>(|_| None);
        if face.files(&mut sources)? != count {
            return Err(D::InvalidArgument);
        }
        let mut files = reserved(count)?;
        let mut remaining = MAXIMUM_TOTAL_BYTES;
        for file in &sources[..count] {
            let file = file.as_deref().ok_or(D::Pointer)?;
            let key = file.reference_key()?;
            if key.len() > MAXIMUM_KEY_BYTES {
                return Err(D::InvalidArgument);
            }
            let key = copy(key)?;
            let loader = file.loader()?;
            let stream = loader.open(&key)?;
            let length = stream.byte_len()?;
            if length == 0 || length > remaining as u64 {
                return Err(D::InvalidArgument);
            }
            let length = length as usize;
            let mut bytes = reserved(length)?;
            bytes.resize(length, 0);
            stream.read_file(&mut bytes)?;
            files.push(Arc::from(bytes));
            remaining -= length;
        }
        let axes = if let Some((axis_face, identity, first)) = axes {
            let final_axes = read_axes(axis_face.as_ref())?;
            if first.has_variations != final_axes.has_variations
                || first.values.len() != final_axes.values.len()
                || first
                    .values
                    .iter()
                    .zip(final_axes.values)
                    .any(|(a, b)| a.tag != b.tag || a.value.to_bits() != b.value.to_bits())
            {
                return Err(D::InvalidArgument);
            }
            let final_source = face.identity()?;
            let final_axis_face = axis_face.identity()?;
            if !Arc::ptr_eq(&identity, &final_source) || !Arc::ptr_eq(&identity, &final_axis_face) {
                return Err(D::InvalidArgument);
            }
            Some(first)
        } else {
            None
        };
        Ok(Arc::new(Self {
            face,
            metadata,
            axes,
            files,
        }))
    }

    /// Borrow the original provider face retained by this snapshot.
    pub fn face(&self) -> &Arc<dyn Direct2dSourceFontFace> {
        &self.face
    }

    /// Return the face metadata recorded at capture.
    pub fn metadata(&self) -> Direct2dOriginalFontMetadata {
        self.metadata
    }

    /// Borrow the original ordered axis values when the provider exposes them.
    pub fn axis_values(&self) -> Option<&[Direct2dOriginalAxisValue]> {
        self.axes.as_ref().map(|value| value.values.as_slice())
    }

    /// Report the captured variation flag of the selected face.
    pub fn has_variations(&self) -> bool {
        self.axes.as_ref().is_some_and(|value| value.has_variations)
    }

    /// Borrow the captured font file storage in provider order.
    pub fn files(&self) -> &[Arc<[u8]>] {
        &self.files
    }

    pub(super) fn selected_sfnt(&self) -> Direct2dResult<SfntFace> {
        let metadata = self.metadata;
        if self.files.len() != 1 || metadata.simulations != 0 || metadata.face_type > 2 {
            return Err(D::NotImplemented);
        }
        let face = SfntFace::new(self.files[0].clone(), metadata.face_index).map_err(font_error)?;
        if face.glyph_count() != Some(metadata.glyph_count) {
            return Err(D::InvalidArgument);
        }
        Ok(face)
    }
}

fn read_axes(source: &dyn Direct2dSourceFontAxes) -> Direct2dResult<AxisValues> {
    let count = source.value_count();
    if count > MAXIMUM_AXES {
        return Err(D::InvalidArgument);
    }
    let has_variations = source.has_variations();
    if has_variations && count == 0 {
        return Err(D::InvalidArgument);
    }
    let mut values = reserved(count)?;
    values.resize(count, Direct2dOriginalAxisValue::default());
    let status = source.read_values(&mut values);
    if status < 0 {
        return Err(D::Provider(status));
    }
    if status != 0 || source.value_count() != count || source.has_variations() != has_variations {
        return Err(D::InvalidArgument);
    }
    let mut tags = HashSet::new();
    tags.try_reserve(count).map_err(|_| D::OutOfMemory)?;
    for value in &values {
        if !value.value.is_finite()
            || value
                .tag
                .to_le_bytes()
                .iter()
                .any(|v| !(32..=126).contains(v))
            || !tags.insert(value.tag)
        {
            return Err(D::InvalidArgument);
        }
    }
    Ok(AxisValues {
        has_variations,
        values,
    })
}
