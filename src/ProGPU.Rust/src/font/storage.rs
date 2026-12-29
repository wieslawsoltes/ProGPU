//! Safe immutable counterparts of original owned, embedded and mapped font leases.
//! No pointer or OS mapping is fabricated. Native mapping requires a separately
//! supplied safe immutable owner; ordinary file loading exposes its owned copy.
use super::{FontError, normalize_managed_sfnt_container};
use std::{
    fmt,
    io::{Read, Seek, SeekFrom},
    ops::{Deref, Range},
    path::Path,
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
};
/// Stable immutable source lease. Implementations must return the same complete
/// byte inventory for their lifetime. Shared handles keep the actual owner alive.
pub trait FontDataLease: Send + Sync {
    /// Borrow the complete stable byte inventory for the life of this owner.
    fn bytes(&self) -> &[u8];
}
impl<T: AsRef<[u8]> + Send + Sync> FontDataLease for T {
    fn bytes(&self) -> &[u8] {
        self.as_ref()
    }
}
struct ReleasingFontLease<L: FontDataLease, F: FnOnce() + Send> {
    owner: L,
    release: Mutex<Option<F>>,
    armed: AtomicBool,
}
impl<L: FontDataLease, F: FnOnce() + Send> FontDataLease for ReleasingFontLease<L, F> {
    fn bytes(&self) -> &[u8] {
        self.owner.bytes()
    }
}
impl<L: FontDataLease, F: FnOnce() + Send> Drop for ReleasingFontLease<L, F> {
    fn drop(&mut self) {
        if !self.armed.load(Ordering::Acquire) {
            return;
        }
        if let Ok(mut guard) = self.release.lock()
            && let Some(callback) = guard.take()
        {
            callback();
        }
    }
}
#[derive(Clone)]
enum Backing {
    Owned(Arc<[u8]>),
    Static(&'static [u8]),
    Shared(Arc<dyn FontDataLease>),
}
/// Actual storage route, independent of OS/provider qualification.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum FontStorageKind {
    /// Reference-counted owned byte allocation.
    Owned,
    /// Static bytes owned by the application image.
    StaticEmbedded,
    /// Complete immutable bytes from an explicitly retained lease.
    SharedLease,
}
/// Original file preference plus an explicit fail-closed mapping requirement.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum FontFileStorage {
    /// Use the original owned fallback in the standard file constructor.
    #[default]
    Automatic,
    /// Explicitly require an independent owned byte copy.
    OwnedCopy,
    /// Require a mapped file. The standard file constructor reports unavailability.
    RequireMapping,
}
/// Failure while selecting, reading, or normalizing immutable font storage.
#[derive(Debug, thiserror::Error)]
pub enum FontStorageError {
    /// The selected font bytes failed parsing or capacity admission.
    #[error(transparent)]
    Font(#[from] FontError),
    /// Underlying file or reader operation failed.
    #[error(transparent)]
    Io(#[from] std::io::Error),
    /// The selected loader has no actual mapping provider.
    #[error("no safe native file mapping provider is installed")]
    MappingUnavailable,
    /// Native filesystem loading is unavailable on the current target.
    #[error("native font files are unavailable on this target")]
    NativeFilesUnavailable,
    /// The selected embedded or stream slice escapes its complete source.
    #[error("invalid embedded font slice")]
    InvalidSlice,
    /// The requested resource name is blank.
    #[error("invalid embedded font resource name")]
    InvalidResourceName,
    /// The selected provider did not return this exact resource name.
    #[error("embedded font resource is missing: {0}")]
    MissingResource(Arc<str>),
    /// The explicitly requested CPU resident-file route is unavailable.
    #[error("the requested resident font execution route is unavailable")]
    UnsupportedExecution,
}
/// Explicit native/browser embedded resource provider. A successful result owns
/// the selected immutable resource lease; no assembly reflection is inferred.
pub trait FontResourceProvider {
    /// Resolve an exact name to its actual immutable owner, or report absence.
    fn font_resource(&self, name: &str) -> Result<Option<FontData>, FontStorageError>;
}
/// Zero-copy embedded resources, including browser/Wasm static assets.
#[derive(Clone, Copy, Debug)]
pub struct StaticFontResource {
    /// Exact provider resource name.
    pub name: &'static str,
    /// Complete embedded font container.
    pub bytes: &'static [u8],
}
/// Ordered static resource inventory. The first matching name wins.
#[derive(Clone, Copy, Debug)]
pub struct StaticFontResources(
    /// Complete static inventory borrowed by the provider.
    pub &'static [StaticFontResource],
);
impl FontResourceProvider for StaticFontResources {
    fn font_resource(&self, name: &str) -> Result<Option<FontData>, FontStorageError> {
        Ok(self
            .0
            .iter()
            .find(|entry| entry.name == name)
            .map(|entry| FontData::embedded(entry.bytes)))
    }
}
/// Immutable bounded slice of the actual storage owner. Cloning or slicing never
/// copies a payload; compressed normalization intentionally creates a new owner.
#[derive(Clone)]
pub struct FontData {
    backing: Backing,
    range: Range<usize>,
}
impl fmt::Debug for FontData {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("FontData")
            .field("kind", &self.kind())
            .field("range", &self.range)
            .finish_non_exhaustive()
    }
}
impl FontData {
    /// Retain the complete supplied owned byte allocation.
    pub fn owned(bytes: impl Into<Arc<[u8]>>) -> Self {
        let bytes = bytes.into();
        let length = bytes.len();
        Self {
            backing: Backing::Owned(bytes),
            range: 0..length,
        }
    }
    /// Borrow static embedded bytes with no payload copy.
    pub fn embedded(bytes: &'static [u8]) -> Self {
        Self {
            backing: Backing::Static(bytes),
            range: 0..bytes.len(),
        }
    }
    /// Retain a caller-selected immutable lease over the complete byte inventory.
    pub fn shared(owner: Arc<dyn FontDataLease>) -> Self {
        let length = owner.bytes().len();
        Self {
            backing: Backing::Shared(owner),
            range: 0..length,
        }
    }
    /// Retain a caller-selected immutable lease without copying its bytes and
    /// run `on_release` once when the last clone derived from this `FontData`
    /// drops.
    pub fn shared_with_release<L, F>(owner: L, on_release: F) -> Self
    where
        L: FontDataLease + 'static,
        F: FnOnce() + Send + 'static,
    {
        let lease = Arc::new(ReleasingFontLease {
            owner,
            release: Mutex::new(Some(on_release)),
            armed: AtomicBool::new(true),
        });
        Self::shared(lease)
    }
    /// Validate caller-owned immutable font bytes without copying them; arms
    /// `on_release` only when `validate` returns `Ok`, guaranteeing that failed
    /// creation never invokes the release callback and successful creation
    /// invokes it exactly once when the last retained reference drops.
    pub fn try_shared_with_release<L, F, T, E>(
        owner: L,
        on_release: F,
        validate: impl FnOnce(Self) -> Result<T, E>,
    ) -> Result<T, E>
    where
        L: FontDataLease + 'static,
        F: FnOnce() + Send + 'static,
    {
        let lease = Arc::new(ReleasingFontLease {
            owner,
            release: Mutex::new(Some(on_release)),
            armed: AtomicBool::new(false),
        });
        let data = Self::shared(lease.clone());
        let output = validate(data)?;
        lease.armed.store(true, Ordering::Release);
        Ok(output)
    }
    /// Report the actual storage route for this view.
    pub fn kind(&self) -> FontStorageKind {
        match &self.backing {
            Backing::Owned(_) => FontStorageKind::Owned,
            Backing::Static(_) => FontStorageKind::StaticEmbedded,
            Backing::Shared(_) => FontStorageKind::SharedLease,
        }
    }
    /// Check identity of the complete backing owner. View ranges are independent.
    pub fn same_owner(&self, other: &Self) -> bool {
        match (&self.backing, &other.backing) {
            (Backing::Owned(a), Backing::Owned(b)) => Arc::ptr_eq(a, b),
            (Backing::Static(a), Backing::Static(b)) => std::ptr::eq(*a, *b),
            (Backing::Shared(a), Backing::Shared(b)) => Arc::ptr_eq(a, b),
            _ => false,
        }
    }
    /// Return the selected range within the complete backing owner.
    pub fn owner_range(&self) -> Range<usize> {
        self.range.clone()
    }
    /// Create a relative subview while retaining the same complete owner.
    pub fn slice(&self, range: Range<usize>) -> Result<Self, FontStorageError> {
        if range.start > range.end || range.end > self.len() {
            return Err(FontStorageError::InvalidSlice);
        }
        Ok(Self {
            backing: self.backing.clone(),
            range: self.range.start + range.start..self.range.start + range.end,
        })
    }
    /// Original embedded-slice positive length and signed offset admission.
    pub fn embedded_slice(&self, offset: i32, length: i32) -> Result<Self, FontStorageError> {
        if offset < 0 || length <= 0 {
            return Err(FontStorageError::InvalidSlice);
        }
        self.slice(
            offset as usize
                ..(offset as usize)
                    .checked_add(length as usize)
                    .ok_or(FontStorageError::InvalidSlice)?,
        )?
        .normalize_managed()
        .map_err(Into::into)
    }
    /// Reuse a complete owned allocation or copy the exact selected view.
    pub fn to_owned_bytes(&self) -> Arc<[u8]> {
        match &self.backing {
            Backing::Owned(bytes) if self.range.start == 0 && self.range.end == bytes.len() => {
                bytes.clone()
            }
            _ => Arc::from(self.as_ref()),
        }
    }
    /// Decode a supported compressed container to its managed SFNT generation.
    /// Uncompressed data retains this exact backing owner and range.
    pub fn normalize_managed(self) -> Result<Self, FontError> {
        if self.len() > i32::MAX as usize {
            return Err(FontError::Capacity);
        }
        if self
            .get(..4)
            .is_some_and(|signature| signature == b"wOFF" || signature == b"wOF2")
        {
            let owned = self.to_owned_bytes();
            drop(self);
            Ok(Self::owned(normalize_managed_sfnt_container(owned)?))
        } else {
            Ok(self)
        }
    }
    /// Safe original fallback when a native mapping cannot be supplied. The
    /// diagnostic remains Owned; this API never labels a full copy as mapped.
    pub fn from_file(
        path: impl AsRef<Path>,
        preference: FontFileStorage,
    ) -> Result<Self, FontStorageError> {
        if cfg!(target_arch = "wasm32") {
            return Err(FontStorageError::NativeFilesUnavailable);
        }
        if preference == FontFileStorage::RequireMapping {
            return Err(FontStorageError::MappingUnavailable);
        }
        let mut file = std::fs::File::open(path)?;
        let mut signature = [0; 4];
        file.read_exact(&mut signature)?;
        file.seek(SeekFrom::Start(0))?;
        Self::from_reader(&mut file)
    }
    /// Read from the current stream position into an independent owner.
    pub fn from_reader(reader: &mut impl Read) -> Result<Self, FontStorageError> {
        let mut bytes = Vec::new();
        reader.read_to_end(&mut bytes)?;
        Ok(Self::owned(bytes).normalize_managed()?)
    }
    /// Resolve the exact nonblank resource name and normalize its selected bytes.
    pub fn from_resource(
        provider: &impl FontResourceProvider,
        name: &str,
    ) -> Result<Self, FontStorageError> {
        if name.trim().is_empty() {
            return Err(FontStorageError::InvalidResourceName);
        }
        let data = provider
            .font_resource(name)?
            .ok_or_else(|| FontStorageError::MissingResource(name.into()))?;
        Ok(data.normalize_managed()?)
    }
    /// Consuming counterpart to the borrowed reader API. The selected reader is
    /// dropped exactly once on success or failure after ownership transfer.
    pub fn from_owned_reader_slice(
        mut reader: impl Read + Seek,
        offset: i32,
        length: i32,
    ) -> Result<Self, FontStorageError> {
        Self::from_reader_slice(&mut reader, offset, length)
    }
    /// Borrow the caller's seekable stream for an exact slice. The caller keeps
    /// the reader; returned data owns a complete independent immutable payload.
    pub fn from_reader_slice(
        reader: &mut (impl Read + Seek),
        offset: i32,
        length: i32,
    ) -> Result<Self, FontStorageError> {
        if offset < 0 || length <= 0 {
            return Err(FontStorageError::InvalidSlice);
        }
        let total = reader.seek(SeekFrom::End(0))?;
        if offset as u64 > total || length as u64 > total - offset as u64 {
            return Err(FontStorageError::InvalidSlice);
        }
        reader.seek(SeekFrom::Start(offset as u64))?;
        let mut bytes = Vec::new();
        bytes
            .try_reserve_exact(length as usize)
            .map_err(|_| FontError::Capacity)?;
        bytes.resize(length as usize, 0);
        reader.read_exact(&mut bytes)?;
        Ok(Self::owned(bytes).normalize_managed()?)
    }
}
impl AsRef<[u8]> for FontData {
    fn as_ref(&self) -> &[u8] {
        let all = match &self.backing {
            Backing::Owned(bytes) => bytes.as_ref(),
            Backing::Static(bytes) => bytes,
            Backing::Shared(owner) => owner.bytes(),
        };
        &all[self.range.clone()]
    }
}
impl Deref for FontData {
    type Target = [u8];
    fn deref(&self) -> &[u8] {
        self.as_ref()
    }
}
impl From<Arc<[u8]>> for FontData {
    fn from(value: Arc<[u8]>) -> Self {
        Self::owned(value)
    }
}
impl From<Vec<u8>> for FontData {
    fn from(value: Vec<u8>) -> Self {
        Self::owned(value)
    }
}
impl From<Box<[u8]>> for FontData {
    fn from(value: Box<[u8]>) -> Self {
        Self::owned(value)
    }
}
impl From<&[u8]> for FontData {
    fn from(value: &[u8]) -> Self {
        Self::owned(value)
    }
}
impl<const N: usize> From<&[u8; N]> for FontData {
    fn from(value: &[u8; N]) -> Self {
        Self::owned(value.as_slice())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::AtomicUsize;

    #[test]
    fn try_shared_with_release_skips_callback_on_failure_and_fires_once_on_last_drop() {
        let releases = Arc::new(AtomicUsize::new(0));
        let counter = releases.clone();
        let failed: Result<FontData, &'static str> = FontData::try_shared_with_release(
            vec![1u8, 2, 3, 4],
            move || {
                counter.fetch_add(1, Ordering::SeqCst);
            },
            |_data| Err("invalid font"),
        );
        assert!(failed.is_err());
        assert_eq!(releases.load(Ordering::SeqCst), 0);

        let counter = releases.clone();
        let source = vec![10u8, 20, 30, 40];
        let source_ptr = source.as_ptr();
        let shared = FontData::try_shared_with_release(
            source,
            move || {
                counter.fetch_add(1, Ordering::SeqCst);
            },
            |data| -> Result<FontData, ()> {
                assert_eq!(data.kind(), FontStorageKind::SharedLease);
                assert_eq!(data.as_ptr(), source_ptr);
                Ok(data)
            },
        )
        .expect("validation succeeded");

        let sub = shared.slice(1..3).expect("valid subslice");
        assert_eq!(&*sub, &[20u8, 30]);
        drop(shared);
        assert_eq!(releases.load(Ordering::SeqCst), 0);
        drop(sub);
        assert_eq!(releases.load(Ordering::SeqCst), 1);
    }
}
