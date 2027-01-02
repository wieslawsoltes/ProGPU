//! Pure-Rust zero-copy NV12 (8-bit 4:2:0) & P010 (10-bit HDR10 4:2:0) hardware video
//! surface descriptors, YCbCr BT.601/BT.709/BT.2020 color conversion, and SMPTE ST.2084 PQ
//! EOTF parity module (Issue #1731, Epic E6.3).

/// Dual-plane hardware video pixel format matching `progpu_native_video_pixel_format`.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum VideoPixelFormat {
    /// 8-bit 4:2:0 dual-plane Y (`R8_UNORM`) + interleaved UV (`RG8_UNORM`).
    Nv12 = 1,
    /// 10-bit-in-16-bit HDR10 4:2:0 dual-plane Y (`R16_UNORM`) + interleaved UV (`RG16_UNORM`).
    P010 = 2,
}

/// YCbCr-to-RGB color matrix selector matching `progpu_native_video_color_matrix`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum VideoColorMatrix {
    /// ITU-R BT.601 (standard definition).
    Bt601 = 0,
    /// ITU-R BT.709 (HD / SDR).
    #[default]
    Bt709 = 1,
    /// ITU-R BT.2020 (UHD / HDR10).
    Bt2020 = 2,
}

/// Video optical-electrical transfer function matching `progpu_native_video_transfer`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum VideoTransferFunction {
    /// Standard SDR BT.709 / sRGB transfer.
    #[default]
    SdrBt709 = 0,
    /// SMPTE ST.2084 Perceptual Quantizer (HDR10).
    St2084Pq = 1,
    /// Hybrid Log-Gamma (ARIB STD-B67 / BT.2100).
    Hlg = 2,
}

/// Zero-copy external video surface import descriptor matching `progpu_native_video_surface_desc`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct VideoSurfaceDescriptor {
    /// Host resource identifier for external binding/unbinding.
    pub resource_id: u64,
    /// Monotonic frame generation incremented when Media Foundation / decoder delivers a new frame.
    pub generation: u64,
    /// NV12 or P010 pixel format.
    pub pixel_format: VideoPixelFormat,
    /// Color primaries/matrix (BT.601, BT.709, or BT.2020).
    pub color_matrix: VideoColorMatrix,
    /// Electro-optical transfer function (BT.709, ST.2084 PQ, or HLG).
    pub transfer_function: VideoTransferFunction,
    /// True for full-range `[0, 1]`, false for studio limited range (`16..235` / `64..940`).
    pub full_range: bool,
    /// Luma plane width in pixels (must be non-zero and even for 4:2:0 chroma subsampling).
    pub width: u32,
    /// Luma plane height in pixels (must be non-zero and even for 4:2:0 chroma subsampling).
    pub height: u32,
    /// Mastering MaxCLL in nits (`0.0` uses default `1000.0`).
    pub max_cll_nits: f32,
    /// Mastering MaxFALL in nits (`0.0` uses default `400.0`).
    pub max_fall_nits: f32,
    /// OS shared handle (Win32 NT HANDLE / DMA-BUF fd / IOSurfaceRef).
    pub shared_handle_or_fd: usize,
    /// Native Y-plane texture/view handle.
    pub y_plane_handle: usize,
    /// Native UV-plane texture/view handle.
    pub uv_plane_handle: usize,
}

impl VideoSurfaceDescriptor {
    /// Validates geometry (even non-zero 4:2:0 dimensions), mastering metadata, and handle presence.
    #[must_use]
    pub fn is_valid(&self) -> bool {
        self.resource_id != 0
            && self.width >= 2
            && self.height >= 2
            && (self.width & 1) == 0
            && (self.height & 1) == 0
            && self.max_cll_nits.is_finite()
            && self.max_fall_nits.is_finite()
            && self.max_cll_nits >= 0.0
            && self.max_fall_nits >= 0.0
            && (self.shared_handle_or_fd != 0
                || (self.y_plane_handle != 0 && self.uv_plane_handle != 0))
    }

    /// Returns the half-resolution 4:2:0 chroma plane dimensions `(width / 2, height / 2)`.
    #[must_use]
    pub const fn chroma_dimensions(&self) -> (u32, u32) {
        (self.width / 2, self.height / 2)
    }

    /// Computes exact logical GPU memory footprint in bytes across Y + UV planes (zero staging).
    #[must_use]
    pub const fn logical_plane_bytes(&self) -> u64 {
        let luma_texels = (self.width as u64) * (self.height as u64);
        let bytes_per_sample = match self.pixel_format {
            VideoPixelFormat::Nv12 => 1u64,
            VideoPixelFormat::P010 => 2u64,
        };
        // 4:2:0 has 1.5 samples per luma pixel (Y = 1.0, interleaved UV = 0.5).
        (luma_texels * 3 / 2) * bytes_per_sample
    }
}

/// Converts normalized YCbCr (`[0, 1]`) to RGB (`[0, 1]`) matching `NativeVideoYuvSurface.wgsl`.
#[must_use]
pub fn ycbcr_to_rgb(
    y_raw: f32,
    cb_raw: f32,
    cr_raw: f32,
    matrix: VideoColorMatrix,
    full_range: bool,
) -> [f32; 3] {
    let (y, cb, cr) = if full_range {
        (y_raw, cb_raw - 0.5, cr_raw - 0.5)
    } else {
        (
            (y_raw - (16.0 / 255.0)) * (255.0 / 219.0),
            (cb_raw - (128.0 / 255.0)) * (255.0 / 224.0),
            (cr_raw - (128.0 / 255.0)) * (255.0 / 224.0),
        )
    };
    let rgb = match matrix {
        VideoColorMatrix::Bt601 => [
            y + 1.402 * cr,
            y - 0.344_136 * cb - 0.714_136 * cr,
            y + 1.772 * cb,
        ],
        VideoColorMatrix::Bt709 => [
            y + 1.574_8 * cr,
            y - 0.187_324 * cb - 0.468_124 * cr,
            y + 1.855_6 * cb,
        ],
        VideoColorMatrix::Bt2020 => [
            y + 1.474_6 * cr,
            y - 0.164_553 * cb - 0.571_353 * cr,
            y + 1.881_4 * cb,
        ],
    };
    [
        rgb[0].clamp(0.0, 1.0),
        rgb[1].clamp(0.0, 1.0),
        rgb[2].clamp(0.0, 1.0),
    ]
}

/// Inverse SMPTE ST.2084 PQ EOTF mapping `[0, 1]` PQ signal to absolute nits `[0, 10000]`.
#[must_use]
pub fn st2084_pq_to_linear_nits(pq: f32) -> f32 {
    let v = pq.clamp(0.0, 1.0);
    const INV_M1: f32 = 1.0 / 0.159_301_76;
    const INV_M2: f32 = 1.0 / 78.843_75;
    const C1: f32 = 0.835_937_5;
    const C2: f32 = 18.851_562;
    const C3: f32 = 18.687_5;
    let vp = v.powf(INV_M2);
    let num = (vp - C1).max(0.0);
    let den = (C2 - C3 * vp).max(1e-6);
    (num / den).powf(INV_M1) * 10_000.0
}

// ============================================================================
// Unified Zero-Copy External Texture Lease, Scene Bindings & Shader Uniforms
// (Parity with progpu_native_external_texture.h & Host C ABI v1.5)
// ============================================================================

/// Standard DRM fourcc constants for Linux DMA-BUF external texture import.
pub mod drm_fourcc {
    /// Little-endian 32-bit XRGB8888 (`'XR24'`).
    pub const XRGB8888: u32 = 0x3432_5258;
    /// Little-endian 32-bit ARGB8888 (`'AR24'`).
    pub const ARGB8888: u32 = 0x3432_5241;
    /// Little-endian 32-bit XBGR8888 (`'XB24'`).
    pub const XBGR8888: u32 = 0x3432_4258;
    /// Little-endian 32-bit ABGR8888 (`'AB24'`).
    pub const ABGR8888: u32 = 0x3432_4241;
    /// 8-bit 4:2:0 dual-plane NV12 (`'NV12'`).
    pub const NV12: u32 = 0x3231_564E;
    /// 10-bit-in-16-bit MSB 4:2:0 dual-plane P010 (`'P010'`).
    pub const P010: u32 = 0x3031_3050;
    /// 64-bit floating-point RGBA16F (`'AB4H'`).
    pub const ABGR16161616F: u32 = 0x4834_4241;
}

/// Packed unsigned integer bit flags carried in `ImageEffect.wgsl` `yuvBlue.w` (`yuv_blue[3]`)
/// matching `PROGPU_NATIVE_IMAGE_EFFECT_EXT_*` in `progpu_native_external_texture.h`.
/// `flags0[1]` is strictly reserved for `requires_effect_mask` (`NativeImageRole::Mask`).
pub mod external_effect_flags {
    /// Native allocation has bottom-left origin (bit 0).
    pub const ORIGIN_BOTTOM_LEFT: u32 = 1 << 0;
    /// Horizontal flip (bit 1).
    pub const FLIP_X: u32 = 1 << 1;
    /// Vertical flip (bit 2).
    pub const FLIP_Y: u32 = 1 << 2;
    /// Bit shift for clockwise quarter-turn rotation (`0..=3`, bits 3..4).
    pub const ROTATION_SHIFT: u32 = 3;
    /// SMPTE ST.2084 PQ EOTF + BT.2020 -> sRGB tone-mapping active (bit 5).
    pub const HDR_PQ: u32 = 1 << 5;
    /// Packed source carries premultiplied alpha (bit 6).
    pub const PREMULTIPLIED_ALPHA: u32 = 1 << 6;
}

/// External native surface handle kind matching `progpu_native_external_texture_handle_kind`.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum ExternalTextureHandleKind {
    /// Uninitialized / invalid handle kind.
    None = 0,
    /// Apple `IOSurfaceRef` (macOS / iOS).
    IOSurface = 1,
    /// Linux DMA-BUF file descriptor(s) with DRM fourcc and modifier.
    DmaBuf = 2,
    /// Android `AHardwareBuffer*`.
    AHardwareBuffer = 3,
    /// Windows DXGI NT shared handle (optional `IDXGIKeyedMutex` or D3D12 fence).
    DxgiSharedHandle = 4,
    /// Dawn `WGPUSharedTextureMemory` handle.
    DawnSharedMemory = 5,
    /// Zero-copy same-device `WGPUTextureView` / `WGPUTexture` lease.
    SameDeviceView = 6,
    /// Browser WebGPU `GPUExternalTexture` / `VideoFrame` lease ID.
    WebGpuVideoFrame = 7,
}

/// External GPU synchronization fence kind matching `progpu_native_external_fence_kind`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum ExternalFenceKind {
    /// No external synchronization primitive.
    #[default]
    None = 0,
    /// Apple `MTLSharedEvent` handle + signaled value.
    MetalSharedEvent = 1,
    /// Linux / Android explicit `sync_fd`.
    SyncFd = 2,
    /// Windows `IDXGIKeyedMutex` acquire/release key pair.
    DxgiKeyedMutex = 3,
    /// Windows D3D12 shared fence NT `HANDLE` + value.
    D3D12FenceNtHandle = 4,
    /// Dawn `WGPUSharedFence` handle + signaled value.
    DawnSharedFence = 5,
}

/// External texture pixel format matching `progpu_native_external_pixel_format`.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum ExternalPixelFormat {
    /// Unknown / unspecified pixel format.
    Unknown = 0,
    /// Packed 8-bit RGBA (`RGBA8Unorm`).
    Rgba8 = 1,
    /// Packed 8-bit BGRA (`BGRA8Unorm`).
    Bgra8 = 2,
    /// 8-bit 4:2:0 dual-plane Y + interleaved UV (`R8Unorm` + `RG8Unorm`).
    Nv12 = 3,
    /// 10-bit-in-16-bit MSB 4:2:0 dual-plane Y + interleaved UV (`R16Unorm` + `RG16Unorm`).
    P010 = 4,
    /// Packed 16-bit half-float HDR RGBA (`RGBA16Float`).
    Rgba16F = 5,
}

impl ExternalPixelFormat {
    /// Returns `true` for 4:2:0 dual-plane YCbCr formats (`Nv12` and `P010`).
    #[must_use]
    pub const fn is_planar(self) -> bool {
        matches!(self, Self::Nv12 | Self::P010)
    }

    /// Returns the number of scene image bindings required (`1` packed RGB, `2` planar luma+chroma).
    #[must_use]
    pub const fn scene_binding_count(self) -> usize {
        if self.is_planar() { 2 } else { 1 }
    }

    /// Returns the canonical DRM fourcc code for Linux DMA-BUF interop.
    #[must_use]
    pub const fn default_drm_fourcc(self, has_alpha: bool) -> u32 {
        match self {
            Self::Rgba8 => {
                if has_alpha {
                    drm_fourcc::ABGR8888
                } else {
                    drm_fourcc::XBGR8888
                }
            }
            Self::Bgra8 => {
                if has_alpha {
                    drm_fourcc::ARGB8888
                } else {
                    drm_fourcc::XRGB8888
                }
            }
            Self::Nv12 => drm_fourcc::NV12,
            Self::P010 => drm_fourcc::P010,
            Self::Rgba16F => drm_fourcc::ABGR16161616F,
            Self::Unknown => 0,
        }
    }
}

/// External texture color space & transfer metadata matching `progpu_native_external_color_space`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum ExternalColorSpace {
    /// Standard sRGB / linear RGB identity.
    #[default]
    Srgb = 0,
    /// ITU-R BT.601 studio limited range (`16..235` / `16..240`).
    Bt601Limited = 1,
    /// ITU-R BT.601 full range (`0..255`).
    Bt601Full = 2,
    /// ITU-R BT.709 studio limited range (`16..235` / `16..240`).
    Bt709Limited = 3,
    /// ITU-R BT.709 full range (`0..255`).
    Bt709Full = 4,
    /// ITU-R BT.2020 + SMPTE ST.2084 PQ studio limited range (`64..940` / `64..960` in 10-bit).
    Bt2020PqLimited = 5,
    /// ITU-R BT.2020 + SMPTE ST.2084 PQ full range.
    Bt2020PqFull = 6,
}

impl ExternalColorSpace {
    /// Returns `true` when this color space uses SMPTE ST.2084 PQ HDR10 transfer.
    #[must_use]
    pub const fn is_hdr_pq(self) -> bool {
        matches!(self, Self::Bt2020PqLimited | Self::Bt2020PqFull)
    }

    /// Returns `true` for full-range quantization, `false` for studio limited range.
    #[must_use]
    pub const fn is_full_range(self) -> bool {
        matches!(
            self,
            Self::Srgb | Self::Bt601Full | Self::Bt709Full | Self::Bt2020PqFull
        )
    }

    /// Returns the corresponding YCbCr-to-RGB color matrix.
    #[must_use]
    pub const fn color_matrix(self) -> VideoColorMatrix {
        match self {
            Self::Bt601Limited | Self::Bt601Full => VideoColorMatrix::Bt601,
            Self::Srgb | Self::Bt709Limited | Self::Bt709Full => VideoColorMatrix::Bt709,
            Self::Bt2020PqLimited | Self::Bt2020PqFull => VideoColorMatrix::Bt2020,
        }
    }

    /// Returns default mastering MaxCLL in nits when unspecified (`0.0`).
    #[must_use]
    pub const fn default_max_cll_nits(self) -> f32 {
        if self.is_hdr_pq() { 1000.0 } else { 0.0 }
    }

    /// Returns default mastering MaxFALL in nits when unspecified (`0.0`).
    #[must_use]
    pub const fn default_max_fall_nits(self) -> f32 {
        if self.is_hdr_pq() { 400.0 } else { 0.0 }
    }
}

/// External image binding role matching `PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_ROLE_*`.
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
#[repr(u32)]
pub enum ExternalTextureBindingRole {
    /// Primary packed RGB/RGBA or planar luma (Y) binding.
    Primary = 0,
    /// Secondary planar interleaved chroma (UV) binding.
    Chroma = 1,
}

/// Per-plane DMA-BUF / multi-plane native layout descriptor.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct ExternalPlaneDescriptor {
    /// Native plane file descriptor or plane handle (`>= 0` for DMA-BUF).
    pub fd_or_handle: i64,
    /// Byte offset from the start of the plane allocation.
    pub offset_bytes: u64,
    /// Row stride in bytes for this plane.
    pub stride_bytes: u32,
    /// Zero-based plane index (`0..=3`).
    pub plane_index: u32,
}

/// Explicit cross-API synchronization fence descriptor.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct ExternalFenceDescriptor {
    /// Synchronization primitive kind.
    pub kind: ExternalFenceKind,
    /// Native fence pointer, NT handle, or `sync_fd`.
    pub handle_or_fd: u64,
    /// Event/fence target value or keyed-mutex acquire/release key.
    pub signal_value: u64,
    /// Optional wait timeout in nanoseconds (`0` for non-blocking / default).
    pub timeout_ns: u64,
}

/// Validation failure reasons for [`ExternalTextureLeaseDescriptor::validate`].
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ExternalTextureValidationError {
    /// `resource_id` was zero.
    ZeroResourceId,
    /// `generation` was zero.
    ZeroGeneration,
    /// `handle_kind` was `None`.
    UnsupportedHandleKind,
    /// `pixel_format` was `Unknown`.
    UnsupportedPixelFormat,
    /// Width or height was zero.
    InvalidDimensions,
    /// Planar 4:2:0 format had odd or `< 2` dimensions.
    OddPlanarDimensions,
    /// `unfilterable_planar` was set on a non-planar pixel format.
    InvalidUnfilterablePlanarFlag,
    /// `rotation_quarter_turns` exceeded `3`.
    InvalidRotationQuarterTurns,
    /// HDR mastering luminance was NaN, infinite, or negative.
    InvalidHdrLuminance,
    /// Primary native handle was null (`0`).
    MissingPrimaryHandle,
    /// Secondary chroma handle was null (`0`) for a planar same-device view.
    MissingChromaHandle,
    /// DMA-BUF descriptor lacked a valid DRM fourcc, plane count, fd, or stride.
    InvalidDmaBufDescriptor,
    /// DXGI keyed mutex flag or fence was used with a non-DXGI handle kind.
    InvalidKeyedMutexConfiguration,
    /// External fence had an invalid handle or negative `sync_fd`.
    InvalidFenceDescriptor,
    /// `iosurface_plane_index` was `>= 4`.
    InvalidIOSurfacePlaneIndex,
}

impl core::fmt::Display for ExternalTextureValidationError {
    fn fmt(&self, f: &mut core::fmt::Formatter<'_>) -> core::fmt::Result {
        match self {
            Self::ZeroResourceId => write!(f, "resource_id must be non-zero"),
            Self::ZeroGeneration => write!(f, "generation must be non-zero"),
            Self::UnsupportedHandleKind => write!(f, "handle_kind must not be None"),
            Self::UnsupportedPixelFormat => write!(f, "pixel_format must not be Unknown"),
            Self::InvalidDimensions => write!(f, "width and height must be positive"),
            Self::OddPlanarDimensions => {
                write!(f, "planar 4:2:0 format requires even width and height >= 2")
            }
            Self::InvalidUnfilterablePlanarFlag => {
                write!(f, "unfilterable_planar is only valid for NV12/P010")
            }
            Self::InvalidRotationQuarterTurns => {
                write!(f, "rotation_quarter_turns must be in 0..=3")
            }
            Self::InvalidHdrLuminance => {
                write!(f, "HDR luminance metadata must be finite and non-negative")
            }
            Self::MissingPrimaryHandle => write!(f, "primary_handle must be non-zero"),
            Self::MissingChromaHandle => {
                write!(
                    f,
                    "planar same-device view requires non-zero secondary_handle"
                )
            }
            Self::InvalidDmaBufDescriptor => {
                write!(
                    f,
                    "DMA-BUF requires non-zero drm_fourcc and valid plane fds/strides"
                )
            }
            Self::InvalidKeyedMutexConfiguration => {
                write!(
                    f,
                    "DXGI keyed mutex flags/fence are only valid for DxgiSharedHandle"
                )
            }
            Self::InvalidFenceDescriptor => {
                write!(
                    f,
                    "external fence requires a valid native handle or sync_fd"
                )
            }
            Self::InvalidIOSurfacePlaneIndex => {
                write!(f, "iosurface_plane_index must be < 4")
            }
        }
    }
}

impl std::error::Error for ExternalTextureValidationError {}

/// Unified pure-Rust external texture lease descriptor matching `progpu_native_external_texture_desc`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct ExternalTextureLeaseDescriptor {
    /// Scene external image resource ID (must be non-zero).
    pub resource_id: u64,
    /// Monotonic frame generation (must be non-zero).
    pub generation: u64,
    /// Platform external surface handle kind.
    pub handle_kind: ExternalTextureHandleKind,
    /// External surface pixel format.
    pub pixel_format: ExternalPixelFormat,
    /// Color space, range, and transfer metadata.
    pub color_space: ExternalColorSpace,
    /// Surface width in pixels.
    pub width: u32,
    /// Surface height in pixels.
    pub height: u32,
    /// Linux DRM fourcc code (required when `handle_kind == DmaBuf`).
    pub drm_fourcc: u32,
    /// Linux DRM format modifier (`0` for linear).
    pub drm_modifier: u64,
    /// Primary native handle (`IOSurfaceRef`, `AHardwareBuffer*`, DXGI `HANDLE`, Dawn memory, `WGPUTextureView`, or video frame ID).
    pub primary_handle: usize,
    /// Optional secondary/chroma native handle or `WGPUTextureView`.
    pub secondary_handle: usize,
    /// Primary plane index for `IOSurface` (`0..=3`).
    pub iosurface_plane_index: u32,
    /// Whether Windows DXGI `IDXGIKeyedMutex` synchronization is active.
    pub uses_keyed_mutex: bool,
    /// DXGI keyed-mutex acquire key or fence wait value.
    pub acquire_key: u64,
    /// DXGI keyed-mutex release key or fence signal value.
    pub release_key: u64,
    /// Whether alpha channel is premultiplied.
    pub premultiplied_alpha: bool,
    /// Whether surface contents are already initialized before import.
    pub is_initialized: bool,
    /// Whether planar planes require unfilterable `textureLoad` sampling.
    pub unfilterable_planar: bool,
    /// Whether native allocation origin is bottom-left (e.g., OpenGL/EGL surfaces).
    pub origin_bottom_left: bool,
    /// Clockwise rotation in quarter-turns (`0`, `1`, `2`, `3`).
    pub rotation_quarter_turns: u8,
    /// Horizontal flip flag.
    pub flip_x: bool,
    /// Vertical flip flag.
    pub flip_y: bool,
    /// Mastering MaxCLL luminance in nits (`0.0` uses color-space default).
    pub hdr_max_luminance_nits: f32,
    /// Mastering MaxFALL luminance in nits (`0.0` uses color-space default).
    pub hdr_max_fall_nits: f32,
    /// Active plane count in `planes` (`0..=4`).
    pub plane_count: u32,
    /// Per-plane descriptors for DMA-BUF or multi-plane allocations.
    pub planes: [ExternalPlaneDescriptor; 4],
    /// Acquire synchronization fence carried with this frame lease.
    pub acquire_fence: ExternalFenceDescriptor,
}

impl ExternalTextureLeaseDescriptor {
    /// Creates a baseline valid descriptor for a given handle kind, format, and dimensions.
    #[must_use]
    pub fn new(
        resource_id: u64,
        generation: u64,
        handle_kind: ExternalTextureHandleKind,
        pixel_format: ExternalPixelFormat,
        width: u32,
        height: u32,
        primary_handle: usize,
    ) -> Self {
        Self {
            resource_id,
            generation,
            handle_kind,
            pixel_format,
            color_space: ExternalColorSpace::Srgb,
            width,
            height,
            drm_fourcc: 0,
            drm_modifier: 0,
            primary_handle,
            secondary_handle: 0,
            iosurface_plane_index: 0,
            uses_keyed_mutex: false,
            acquire_key: 0,
            release_key: 0,
            premultiplied_alpha: true,
            is_initialized: true,
            unfilterable_planar: false,
            origin_bottom_left: false,
            rotation_quarter_turns: 0,
            flip_x: false,
            flip_y: false,
            hdr_max_luminance_nits: 0.0,
            hdr_max_fall_nits: 0.0,
            plane_count: 0,
            planes: [ExternalPlaneDescriptor::default(); 4],
            acquire_fence: ExternalFenceDescriptor::default(),
        }
    }

    /// Validates all handle, format, planar geometry, DRM plane, orientation, HDR, and fence invariants.
    pub fn validate(&self) -> Result<(), ExternalTextureValidationError> {
        if self.resource_id == 0 {
            return Err(ExternalTextureValidationError::ZeroResourceId);
        }
        if self.generation == 0 {
            return Err(ExternalTextureValidationError::ZeroGeneration);
        }
        if self.handle_kind == ExternalTextureHandleKind::None {
            return Err(ExternalTextureValidationError::UnsupportedHandleKind);
        }
        if self.pixel_format == ExternalPixelFormat::Unknown {
            return Err(ExternalTextureValidationError::UnsupportedPixelFormat);
        }
        if self.width == 0 || self.height == 0 {
            return Err(ExternalTextureValidationError::InvalidDimensions);
        }
        let is_planar = self.pixel_format.is_planar();
        if is_planar {
            if self.width < 2 || self.height < 2 || (self.width & 1) != 0 || (self.height & 1) != 0
            {
                return Err(ExternalTextureValidationError::OddPlanarDimensions);
            }
        } else if self.unfilterable_planar {
            return Err(ExternalTextureValidationError::InvalidUnfilterablePlanarFlag);
        }

        if self.rotation_quarter_turns > 3 {
            return Err(ExternalTextureValidationError::InvalidRotationQuarterTurns);
        }
        if !self.hdr_max_luminance_nits.is_finite()
            || self.hdr_max_luminance_nits < 0.0
            || !self.hdr_max_fall_nits.is_finite()
            || self.hdr_max_fall_nits < 0.0
        {
            return Err(ExternalTextureValidationError::InvalidHdrLuminance);
        }

        if self.uses_keyed_mutex && self.handle_kind != ExternalTextureHandleKind::DxgiSharedHandle
        {
            return Err(ExternalTextureValidationError::InvalidKeyedMutexConfiguration);
        }
        if self.acquire_fence.kind == ExternalFenceKind::DxgiKeyedMutex
            && self.handle_kind != ExternalTextureHandleKind::DxgiSharedHandle
        {
            return Err(ExternalTextureValidationError::InvalidKeyedMutexConfiguration);
        }

        match self.handle_kind {
            ExternalTextureHandleKind::DmaBuf => {
                if self.drm_fourcc == 0 || self.plane_count == 0 || self.plane_count > 4 {
                    return Err(ExternalTextureValidationError::InvalidDmaBufDescriptor);
                }
                if is_planar && self.plane_count < 2 {
                    return Err(ExternalTextureValidationError::InvalidDmaBufDescriptor);
                }
                for plane in &self.planes[..self.plane_count as usize] {
                    if plane.fd_or_handle < 0 || plane.stride_bytes == 0 {
                        return Err(ExternalTextureValidationError::InvalidDmaBufDescriptor);
                    }
                }
            }
            ExternalTextureHandleKind::IOSurface => {
                if self.primary_handle == 0 {
                    return Err(ExternalTextureValidationError::MissingPrimaryHandle);
                }
                if self.iosurface_plane_index >= 4 {
                    return Err(ExternalTextureValidationError::InvalidIOSurfacePlaneIndex);
                }
            }
            ExternalTextureHandleKind::SameDeviceView => {
                if self.primary_handle == 0 {
                    return Err(ExternalTextureValidationError::MissingPrimaryHandle);
                }
                if is_planar && self.secondary_handle == 0 {
                    return Err(ExternalTextureValidationError::MissingChromaHandle);
                }
            }
            ExternalTextureHandleKind::AHardwareBuffer
            | ExternalTextureHandleKind::DxgiSharedHandle
            | ExternalTextureHandleKind::DawnSharedMemory
            | ExternalTextureHandleKind::WebGpuVideoFrame => {
                if self.primary_handle == 0 {
                    return Err(ExternalTextureValidationError::MissingPrimaryHandle);
                }
            }
            ExternalTextureHandleKind::None => {
                return Err(ExternalTextureValidationError::UnsupportedHandleKind);
            }
        }

        match self.acquire_fence.kind {
            ExternalFenceKind::None => {}
            ExternalFenceKind::SyncFd => {
                if (self.acquire_fence.handle_or_fd as i64) < 0 {
                    return Err(ExternalTextureValidationError::InvalidFenceDescriptor);
                }
            }
            ExternalFenceKind::DxgiKeyedMutex => {}
            ExternalFenceKind::MetalSharedEvent
            | ExternalFenceKind::D3D12FenceNtHandle
            | ExternalFenceKind::DawnSharedFence => {
                if self.acquire_fence.handle_or_fd == 0 {
                    return Err(ExternalTextureValidationError::InvalidFenceDescriptor);
                }
            }
        }

        Ok(())
    }

    /// Builds exact `PRIMARY` (or `PRIMARY` + `CHROMA` for NV12/P010) scene image bindings
    /// ordered strictly by `(resource_id, role)` for zero-copy single-pass shader composition.
    pub fn build_scene_bindings(
        &self,
        primary_view_handle: usize,
        chroma_view_handle: usize,
    ) -> Result<Vec<ExternalTextureSceneBinding>, ExternalTextureValidationError> {
        self.validate()?;
        if primary_view_handle == 0 {
            return Err(ExternalTextureValidationError::MissingPrimaryHandle);
        }

        let is_planar = self.pixel_format.is_planar();
        if is_planar && chroma_view_handle == 0 {
            return Err(ExternalTextureValidationError::MissingChromaHandle);
        }

        let mut bindings = Vec::with_capacity(self.pixel_format.scene_binding_count());
        bindings.push(ExternalTextureSceneBinding {
            resource_id: self.resource_id,
            role: ExternalTextureBindingRole::Primary,
            generation: self.generation,
            width: self.width,
            height: self.height,
            texture_view_handle: primary_view_handle,
            is_unfilterable: is_planar && self.unfilterable_planar,
        });

        if is_planar {
            bindings.push(ExternalTextureSceneBinding {
                resource_id: self.resource_id,
                role: ExternalTextureBindingRole::Chroma,
                generation: self.generation,
                width: self.width / 2,
                height: self.height / 2,
                texture_view_handle: chroma_view_handle,
                is_unfilterable: self.unfilterable_planar,
            });
        }

        Ok(bindings)
    }

    /// Computes single-pass `ImageEffect.wgsl` YCbCr/PQ color conversion and UV orientation uniforms
    /// matching `progpu_native_external_texture_fill_image_effect` & `MediaVideoPresentation`.
    pub fn compute_shader_uniforms(
        &self,
    ) -> Result<ExternalTextureShaderUniforms, ExternalTextureValidationError> {
        self.validate()?;

        let is_planar = self.pixel_format.is_planar();
        let is_p010 = self.pixel_format == ExternalPixelFormat::P010;
        let is_full = self.color_space.is_full_range();
        let is_hdr_pq = self.color_space.is_hdr_pq();

        // Matches MediaVideoPresentation.GetYuvConversion & progpu_native_external_texture.cpp
        // bit-for-bit, including MSB-in-16-bit UNORM16 scaling for P010 (`* 64 / 65535`).
        let (y_bias, y_scale, uv_bias, uv_scale) = if !is_planar {
            (0.0f32, 1.0f32, 0.0f32, 1.0f32)
        } else if is_p010 {
            const DENOM: f32 = 65535.0;
            if is_full {
                (
                    0.0,
                    DENOM / (1023.0 * 64.0),
                    (512.0 * 64.0) / DENOM,
                    DENOM / (1023.0 * 64.0),
                )
            } else {
                (
                    (64.0 * 64.0) / DENOM,
                    DENOM / (876.0 * 64.0),
                    (512.0 * 64.0) / DENOM,
                    DENOM / (896.0 * 64.0),
                )
            }
        } else if is_full {
            (0.0, 1.0, 128.0 / 255.0, 1.0)
        } else {
            (16.0 / 255.0, 255.0 / 219.0, 128.0 / 255.0, 255.0 / 224.0)
        };

        let (r_cr, g_cb, g_cr, b_cb) = if !is_planar {
            (0.0f32, 0.0f32, 0.0f32, 0.0f32)
        } else {
            match self.color_space.color_matrix() {
                VideoColorMatrix::Bt601 => (1.402, -0.344_136, -0.714_136, 1.772),
                VideoColorMatrix::Bt709 => (1.574_8, -0.187_324, -0.468_124, 1.855_6),
                VideoColorMatrix::Bt2020 => (1.474_6, -0.164_553, -0.571_353, 1.881_4),
            }
        };

        let max_cll_nits = if self.hdr_max_luminance_nits > 0.0 {
            self.hdr_max_luminance_nits
        } else {
            self.color_space.default_max_cll_nits()
        };
        let max_fall_nits = if self.hdr_max_fall_nits > 0.0 {
            self.hdr_max_fall_nits
        } else {
            self.color_space.default_max_fall_nits()
        };

        // Matches progpu_native_external_texture.cpp & ImageEffect.wgsl packed bit layout:
        // bit 0 = origin_bottom_left, bit 1 = flip_x, bit 2 = flip_y,
        // bits 3..4 = rotation_quarter_turns, bit 5 = HDR PQ, bit 6 = premultiplied alpha.
        let premultiplied = !is_planar && self.premultiplied_alpha;
        let ext_flags: u32 = if self.origin_bottom_left {
            external_effect_flags::ORIGIN_BOTTOM_LEFT
        } else {
            0
        } | if self.flip_x {
            external_effect_flags::FLIP_X
        } else {
            0
        } | if self.flip_y {
            external_effect_flags::FLIP_Y
        } else {
            0
        } | (((self.rotation_quarter_turns as u32) & 0x3)
            << external_effect_flags::ROTATION_SHIFT)
            | if is_hdr_pq {
                external_effect_flags::HDR_PQ
            } else {
                0
            }
            | if premultiplied {
                external_effect_flags::PREMULTIPLIED_ALPHA
            } else {
                0
            };

        let uv_transform = compute_orientation_uv_transform(
            self.origin_bottom_left,
            self.flip_x,
            self.flip_y,
            self.rotation_quarter_turns,
        );

        let (yuv_red, yuv_green, yuv_blue) = if is_planar {
            (
                [1.0, 0.0, r_cr, max_cll_nits],
                [1.0, g_cb, g_cr, max_fall_nits],
                [1.0, b_cb, 0.0, ext_flags as f32],
            )
        } else {
            (
                [1.0, 0.0, 0.0, max_cll_nits],
                [0.0, 1.0, 0.0, max_fall_nits],
                [0.0, 0.0, 1.0, ext_flags as f32],
            )
        };

        Ok(ExternalTextureShaderUniforms {
            texture0: [self.width as f32, self.height as f32, 0.0, 0.0],
            // flags0[1] is strictly reserved for requires_effect_mask (NativeImageRole::Mask).
            flags0: [if is_planar { 1.0 } else { 0.0 }, 0.0, 0.0, 0.0],
            yuv_range: [y_bias, y_scale, uv_bias, uv_scale],
            yuv_red,
            yuv_green,
            yuv_blue,
            uv_transform,
            unfilterable_planar: is_planar && self.unfilterable_planar,
        })
    }
}

/// Computes the 2x3 UV affine transform `[m00, m01, tx, m10, m11, ty]` around `(0.5, 0.5)` matching
/// `progpu_native_external_texture_fill_uv_transform` using `S * R` composition (apply clockwise
/// quarter-turn rotation `R` first, then horizontal/vertical flip & bottom-left origin `S`).
#[must_use]
pub fn compute_orientation_uv_transform(
    origin_bottom_left: bool,
    flip_x: bool,
    flip_y: bool,
    rotation_quarter_turns: u8,
) -> [f32; 6] {
    let (r00, r01, r10, r11) = match rotation_quarter_turns & 0x3 {
        1 => (0.0f32, 1.0f32, -1.0f32, 0.0f32), // 90 deg CW: (u, v) -> (v, 1 - u)
        2 => (-1.0f32, 0.0f32, 0.0f32, -1.0f32), // 180 deg: (u, v) -> (1 - u, 1 - v)
        3 => (0.0f32, -1.0f32, 1.0f32, 0.0f32), // 270 deg CW: (u, v) -> (1 - v, u)
        _ => (1.0f32, 0.0f32, 0.0f32, 1.0f32),  // 0 deg
    };
    let sx = if flip_x { -1.0f32 } else { 1.0f32 };
    let sy = if flip_y ^ origin_bottom_left {
        -1.0f32
    } else {
        1.0f32
    };
    // Compose S * R so rotation happens first, followed by flip/origin_bottom_left.
    let m00 = sx * r00;
    let m01 = sx * r01;
    let m10 = sy * r10;
    let m11 = sy * r11;
    let tx = 0.5 - 0.5 * (m00 + m01);
    let ty = 0.5 - 0.5 * (m10 + m11);
    [m00, m01, tx, m10, m11, ty]
}

/// Resolved external scene image binding ready for GPU render-pass bind-group population.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct ExternalTextureSceneBinding {
    /// Host scene external image resource ID.
    pub resource_id: u64,
    /// Binding role (`Primary` or `Chroma`).
    pub role: ExternalTextureBindingRole,
    /// Monotonic frame generation.
    pub generation: u64,
    /// Plane width in pixels (`width / 2` for 4:2:0 `Chroma`).
    pub width: u32,
    /// Plane height in pixels (`height / 2` for 4:2:0 `Chroma`).
    pub height: u32,
    /// Native `WGPUTextureView` handle.
    pub texture_view_handle: usize,
    /// Whether unfilterable `textureLoad` binding layout is required.
    pub is_unfilterable: bool,
}

/// Precomputed single-pass shader uniforms matching `ImageEffect.wgsl` & `progpu_native_scene_image_effect`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct ExternalTextureShaderUniforms {
    /// `[width, height, 0, 0]`.
    pub texture0: [f32; 4],
    /// `[is_planar, 0, 0, 0]` (`flags0[1]` is strictly reserved for effect masks).
    pub flags0: [f32; 4],
    /// `[y_bias, y_scale, uv_bias, uv_scale]`.
    pub yuv_range: [f32; 4],
    /// `[r_y, r_cb, r_cr, max_cll_nits]`.
    pub yuv_red: [f32; 4],
    /// `[g_y, g_cb, g_cr, max_fall_nits]`.
    pub yuv_green: [f32; 4],
    /// `[b_y, b_cb, b_cr, external_effect_flags]` (`external_effect_flags::*` bitmask).
    pub yuv_blue: [f32; 4],
    /// 2x3 orientation UV transform `[m00, m01, tx, m10, m11, ty]` (`S * R`).
    pub uv_transform: [f32; 6],
    /// Whether planar planes require unfilterable `textureLoad` sampling.
    pub unfilterable_planar: bool,
}

impl ExternalTextureShaderUniforms {
    /// Returns the packed [`external_effect_flags`] bitmask encoded in `yuv_blue[3]`.
    #[must_use]
    pub fn packed_effect_flags(&self) -> u32 {
        (self.yuv_blue[3].max(0.0) + 0.5) as u32
    }

    /// Returns `true` when ST.2084 PQ HDR10 transfer is encoded in `yuv_blue[3]`.
    #[must_use]
    pub fn is_hdr_pq(&self) -> bool {
        (self.packed_effect_flags() & external_effect_flags::HDR_PQ) != 0
    }

    /// Returns `true` when packed source premultiplied-alpha unpremultiplication is encoded in `yuv_blue[3]`.
    #[must_use]
    pub fn is_premultiplied_alpha(&self) -> bool {
        (self.packed_effect_flags() & external_effect_flags::PREMULTIPLIED_ALPHA) != 0
    }

    /// Evaluates the 2x3 orientation UV transform at normalized coordinates `(u, v)`.
    #[must_use]
    pub fn transform_uv(&self, u: f32, v: f32) -> [f32; 2] {
        let [m00, m01, tx, m10, m11, ty] = self.uv_transform;
        [m00 * u + m01 * v + tx, m10 * u + m11 * v + ty]
    }

    /// Evaluates the YCbCr-to-RGB color transform encoded in these uniforms on `[0, 1]` samples.
    #[must_use]
    pub fn apply_yuv_to_rgb(&self, y_raw: f32, cb_raw: f32, cr_raw: f32) -> [f32; 3] {
        let y = (y_raw - self.yuv_range[0]) * self.yuv_range[1];
        let cb = (cb_raw - self.yuv_range[2]) * self.yuv_range[3];
        let cr = (cr_raw - self.yuv_range[2]) * self.yuv_range[3];
        let r = self.yuv_red[0] * y + self.yuv_red[1] * cb + self.yuv_red[2] * cr;
        let g = self.yuv_green[0] * y + self.yuv_green[1] * cb + self.yuv_green[2] * cr;
        let b = self.yuv_blue[0] * y + self.yuv_blue[1] * cb + self.yuv_blue[2] * cr;
        [r.clamp(0.0, 1.0), g.clamp(0.0, 1.0), b.clamp(0.0, 1.0)]
    }
}

/// Tracks explicit GPU access scoping (`begin_access` / `end_access`) and queue submission
/// retirement so frame producers never recycle a backing surface while the GPU is reading it.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct ExternalTextureLeaseTracker {
    access_active: bool,
    last_submission_index: u64,
    active_fence: ExternalFenceDescriptor,
    access_count: u64,
}

impl ExternalTextureLeaseTracker {
    /// Creates an idle retirement tracker with no active GPU access.
    #[must_use]
    pub const fn new() -> Self {
        Self {
            access_active: false,
            last_submission_index: 0,
            active_fence: ExternalFenceDescriptor {
                kind: ExternalFenceKind::None,
                handle_or_fd: 0,
                signal_value: 0,
                timeout_ns: 0,
            },
            access_count: 0,
        }
    }

    /// Returns `true` while a `begin_access`..`end_access` GPU read scope is active.
    #[must_use]
    pub const fn is_access_active(&self) -> bool {
        self.access_active
    }

    /// Returns the highest queue submission index that sampled this external texture lease.
    #[must_use]
    pub const fn last_submission_index(&self) -> u64 {
        self.last_submission_index
    }

    /// Returns the acquire fence bound to the most recent access scope.
    #[must_use]
    pub const fn active_fence(&self) -> ExternalFenceDescriptor {
        self.active_fence
    }

    /// Returns total completed or active GPU access scopes recorded on this lease.
    #[must_use]
    pub const fn access_count(&self) -> u64 {
        self.access_count
    }

    /// Begins an explicit GPU read access scope, rejecting nested double-acquire.
    pub fn begin_access(&mut self, fence: ExternalFenceDescriptor) -> Result<(), &'static str> {
        if self.access_active {
            return Err("external texture access is already active");
        }
        self.access_active = true;
        self.active_fence = fence;
        self.access_count += 1;
        Ok(())
    }

    /// Ends GPU read access and records the submitted queue fence index for retirement polling.
    pub fn end_access(&mut self, submission_index: u64) -> Result<(), &'static str> {
        if !self.access_active {
            return Err("external texture access is not active");
        }
        self.access_active = false;
        if submission_index > self.last_submission_index {
            self.last_submission_index = submission_index;
        }
        Ok(())
    }

    /// Returns `true` when access is not active and the GPU queue has retired `last_submission_index`.
    #[must_use]
    pub const fn is_retired(&self, completed_submission_index: u64) -> bool {
        !self.access_active && completed_submission_index >= self.last_submission_index
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::native_scene::engine::hdr::linear_nits_to_st2084_pq;

    #[test]
    fn nv12_and_p010_video_descriptors_validate_and_compute_420_bytes() {
        let nv12 = VideoSurfaceDescriptor {
            resource_id: 1,
            generation: 1,
            pixel_format: VideoPixelFormat::Nv12,
            color_matrix: VideoColorMatrix::Bt709,
            transfer_function: VideoTransferFunction::SdrBt709,
            full_range: false,
            width: 3840,
            height: 2160,
            max_cll_nits: 0.0,
            max_fall_nits: 0.0,
            shared_handle_or_fd: 0x100,
            y_plane_handle: 0,
            uv_plane_handle: 0,
        };
        assert!(nv12.is_valid());
        assert_eq!(nv12.chroma_dimensions(), (1920, 1080));
        assert_eq!(nv12.logical_plane_bytes(), 3840 * 2160 * 3 / 2);

        let p010 = VideoSurfaceDescriptor {
            pixel_format: VideoPixelFormat::P010,
            color_matrix: VideoColorMatrix::Bt2020,
            transfer_function: VideoTransferFunction::St2084Pq,
            max_cll_nits: 1000.0,
            ..nv12
        };
        assert!(p010.is_valid());
        assert_eq!(p010.logical_plane_bytes(), 3840 * 2160 * 3);

        // Odd 4:2:0 dimensions must fail closed.
        let odd = VideoSurfaceDescriptor {
            width: 1921,
            ..nv12
        };
        assert!(!odd.is_valid());
    }

    #[test]
    fn ycbcr_white_black_and_pq_eotf_roundtrip() {
        // Studio limited white (Y=235, Cb=128, Cr=128) -> RGB (1, 1, 1) across all 3 matrices.
        for matrix in [
            VideoColorMatrix::Bt601,
            VideoColorMatrix::Bt709,
            VideoColorMatrix::Bt2020,
        ] {
            let white = ycbcr_to_rgb(235.0 / 255.0, 128.0 / 255.0, 128.0 / 255.0, matrix, false);
            assert!(white.iter().all(|c| (*c - 1.0).abs() < 1e-3));
            let black = ycbcr_to_rgb(16.0 / 255.0, 128.0 / 255.0, 128.0 / 255.0, matrix, false);
            assert!(black.iter().all(|c| c.abs() < 1e-3));
        }

        // ST.2084 PQ OETF -> EOTF round-trip at 200 nits and 1000 nits.
        for nits in [80.0f32, 200.0, 1000.0, 4000.0] {
            let pq = linear_nits_to_st2084_pq(nits);
            let recovered = st2084_pq_to_linear_nits(pq);
            assert!(
                (recovered - nits).abs() / nits < 1e-3,
                "nits={nits}, recovered={recovered}"
            );
        }
    }

    #[test]
    fn external_texture_all_seven_handle_kinds_validate_and_build_bindings() {
        // 1. IOSurface (BGRA8 + MetalSharedEvent)
        let mut ios = ExternalTextureLeaseDescriptor::new(
            10,
            1,
            ExternalTextureHandleKind::IOSurface,
            ExternalPixelFormat::Bgra8,
            1920,
            1080,
            0x1001,
        );
        ios.acquire_fence = ExternalFenceDescriptor {
            kind: ExternalFenceKind::MetalSharedEvent,
            handle_or_fd: 0x2001,
            signal_value: 7,
            timeout_ns: 0,
        };
        let ios_bindings = ios
            .build_scene_bindings(0xA001, 0)
            .expect("IOSurface valid");
        assert_eq!(ios_bindings.len(), 1);
        assert_eq!(ios_bindings[0].role, ExternalTextureBindingRole::Primary);

        // 2. DMA-BUF (NV12 dual-plane + SyncFd)
        let mut dmabuf = ExternalTextureLeaseDescriptor::new(
            11,
            2,
            ExternalTextureHandleKind::DmaBuf,
            ExternalPixelFormat::Nv12,
            1920,
            1080,
            0,
        );
        dmabuf.color_space = ExternalColorSpace::Bt709Limited;
        dmabuf.drm_fourcc = drm_fourcc::NV12;
        dmabuf.drm_modifier = 0x0100_0000_0000_0001;
        dmabuf.plane_count = 2;
        dmabuf.planes[0] = ExternalPlaneDescriptor {
            fd_or_handle: 14,
            offset_bytes: 0,
            stride_bytes: 1920,
            plane_index: 0,
        };
        dmabuf.planes[1] = ExternalPlaneDescriptor {
            fd_or_handle: 14,
            offset_bytes: 1920 * 1080,
            stride_bytes: 1920,
            plane_index: 1,
        };
        dmabuf.acquire_fence = ExternalFenceDescriptor {
            kind: ExternalFenceKind::SyncFd,
            handle_or_fd: 15,
            signal_value: 0,
            timeout_ns: 0,
        };
        let dmabuf_bindings = dmabuf
            .build_scene_bindings(0xB001, 0xB002)
            .expect("DMA-BUF NV12 valid");
        assert_eq!(dmabuf_bindings.len(), 2);
        assert_eq!(dmabuf_bindings[0].role, ExternalTextureBindingRole::Primary);
        assert_eq!(dmabuf_bindings[0].width, 1920);
        assert_eq!(dmabuf_bindings[1].role, ExternalTextureBindingRole::Chroma);
        assert_eq!(dmabuf_bindings[1].width, 960);
        assert_eq!(dmabuf_bindings[1].height, 540);

        // 3. AHardwareBuffer
        let ahb = ExternalTextureLeaseDescriptor::new(
            12,
            1,
            ExternalTextureHandleKind::AHardwareBuffer,
            ExternalPixelFormat::Rgba8,
            1080,
            2400,
            0x3001,
        );
        assert!(ahb.validate().is_ok());

        // 4. DXGI SharedHandle + KeyedMutex (P010 HDR10)
        let mut dxgi = ExternalTextureLeaseDescriptor::new(
            13,
            3,
            ExternalTextureHandleKind::DxgiSharedHandle,
            ExternalPixelFormat::P010,
            3840,
            2160,
            0x4001,
        );
        dxgi.color_space = ExternalColorSpace::Bt2020PqLimited;
        dxgi.uses_keyed_mutex = true;
        dxgi.acquire_key = 1;
        dxgi.release_key = 2;
        dxgi.hdr_max_luminance_nits = 1000.0;
        dxgi.acquire_fence = ExternalFenceDescriptor {
            kind: ExternalFenceKind::DxgiKeyedMutex,
            handle_or_fd: 0x4001,
            signal_value: 1,
            timeout_ns: 0,
        };
        let dxgi_bindings = dxgi
            .build_scene_bindings(0xC001, 0xC002)
            .expect("DXGI P010 valid");
        assert_eq!(dxgi_bindings.len(), 2);
        assert_eq!(dxgi_bindings[1].width, 1920);
        assert_eq!(dxgi_bindings[1].height, 1080);

        // 5. Dawn SharedTextureMemory + SharedFence
        let mut dawn = ExternalTextureLeaseDescriptor::new(
            14,
            1,
            ExternalTextureHandleKind::DawnSharedMemory,
            ExternalPixelFormat::Rgba16F,
            2560,
            1440,
            0x5001,
        );
        dawn.acquire_fence = ExternalFenceDescriptor {
            kind: ExternalFenceKind::DawnSharedFence,
            handle_or_fd: 0x5002,
            signal_value: 99,
            timeout_ns: 0,
        };
        assert!(dawn.validate().is_ok());

        // 6. SameDeviceView (NV12 dual view)
        let mut same_dev = ExternalTextureLeaseDescriptor::new(
            15,
            1,
            ExternalTextureHandleKind::SameDeviceView,
            ExternalPixelFormat::Nv12,
            1280,
            720,
            0x6001,
        );
        same_dev.secondary_handle = 0x6002;
        same_dev.unfilterable_planar = true;
        let sd_bindings = same_dev
            .build_scene_bindings(0x6001, 0x6002)
            .expect("SameDeviceView NV12 valid");
        assert!(sd_bindings[0].is_unfilterable);
        assert!(sd_bindings[1].is_unfilterable);

        // 7. WebGPU VideoFrame
        let web_frame = ExternalTextureLeaseDescriptor::new(
            16,
            1,
            ExternalTextureHandleKind::WebGpuVideoFrame,
            ExternalPixelFormat::Rgba8,
            1920,
            1080,
            42,
        );
        assert!(web_frame.validate().is_ok());
    }

    #[test]
    fn external_texture_shader_uniforms_match_bt601_bt709_bt2020_pq_and_orientation() {
        for (color_space, matrix, full_range) in [
            (
                ExternalColorSpace::Bt601Limited,
                VideoColorMatrix::Bt601,
                false,
            ),
            (ExternalColorSpace::Bt601Full, VideoColorMatrix::Bt601, true),
            (
                ExternalColorSpace::Bt709Limited,
                VideoColorMatrix::Bt709,
                false,
            ),
            (ExternalColorSpace::Bt709Full, VideoColorMatrix::Bt709, true),
            (
                ExternalColorSpace::Bt2020PqLimited,
                VideoColorMatrix::Bt2020,
                false,
            ),
            (
                ExternalColorSpace::Bt2020PqFull,
                VideoColorMatrix::Bt2020,
                true,
            ),
        ] {
            let mut desc = ExternalTextureLeaseDescriptor::new(
                100,
                1,
                ExternalTextureHandleKind::IOSurface,
                ExternalPixelFormat::Nv12,
                1920,
                1080,
                0xBEEF,
            );
            desc.color_space = color_space;
            let uniforms = desc.compute_shader_uniforms().expect("uniforms valid");
            assert_eq!(uniforms.flags0[0], 1.0);
            // flags0[1] must NEVER be overloaded for HDR/PQ (reserved for NativeImageRole::Mask).
            assert_eq!(uniforms.flags0[1], 0.0);
            assert_eq!(uniforms.is_hdr_pq(), color_space.is_hdr_pq());
            assert!(!uniforms.is_premultiplied_alpha());

            // White and black neutral chroma (Cb=128/255, Cr=128/255) round-trip cleanly.
            let y_white = if full_range { 1.0 } else { 235.0 / 255.0 };
            let y_black = if full_range { 0.0 } else { 16.0 / 255.0 };
            let white = uniforms.apply_yuv_to_rgb(y_white, 128.0 / 255.0, 128.0 / 255.0);
            let black = uniforms.apply_yuv_to_rgb(y_black, 128.0 / 255.0, 128.0 / 255.0);
            assert!(white.iter().all(|c| (*c - 1.0).abs() < 1e-3));
            assert!(black.iter().all(|c| c.abs() < 1e-3));

            if !full_range {
                // Studio limited range matches ycbcr_to_rgb within 1e-4 everywhere.
                let got = uniforms.apply_yuv_to_rgb(0.5, 0.35, 0.72);
                let expected = ycbcr_to_rgb(0.5, 0.35, 0.72, matrix, false);
                for (c, (got_ch, exp_ch)) in got.iter().zip(expected.iter()).enumerate() {
                    assert!(
                        (got_ch - exp_ch).abs() < 1e-4,
                        "cs={color_space:?} c={c} got={got_ch} expected={exp_ch}"
                    );
                }
            }
        }

        // P010 10-bit MSB-in-16-bit UNORM16 limited white & black (matching MediaVideoPresentation & C++).
        let mut p010 = ExternalTextureLeaseDescriptor::new(
            101,
            1,
            ExternalTextureHandleKind::DxgiSharedHandle,
            ExternalPixelFormat::P010,
            3840,
            2160,
            0xCAFE,
        );
        p010.color_space = ExternalColorSpace::Bt2020PqLimited;
        p010.hdr_max_luminance_nits = 4000.0;
        p010.hdr_max_fall_nits = 600.0;
        p010.origin_bottom_left = true;
        p010.rotation_quarter_turns = 1;
        let p010_u = p010.compute_shader_uniforms().expect("P010 uniforms");
        assert_eq!(p010_u.flags0[0], 1.0);
        assert_eq!(p010_u.flags0[1], 0.0);
        assert_eq!(p010_u.yuv_red[3], 4000.0);
        assert_eq!(p010_u.yuv_green[3], 600.0);
        let expected_p010_flags = external_effect_flags::ORIGIN_BOTTOM_LEFT
            | (1u32 << external_effect_flags::ROTATION_SHIFT)
            | external_effect_flags::HDR_PQ;
        assert_eq!(p010_u.packed_effect_flags(), expected_p010_flags);
        assert_eq!(p010_u.yuv_blue[3], expected_p010_flags as f32);
        assert!(p010_u.is_hdr_pq());
        let white10 = p010_u.apply_yuv_to_rgb(
            (940.0 * 64.0) / 65535.0,
            (512.0 * 64.0) / 65535.0,
            (512.0 * 64.0) / 65535.0,
        );
        assert!(white10.iter().all(|c| (*c - 1.0).abs() < 1e-3));
        let black10 = p010_u.apply_yuv_to_rgb(
            (64.0 * 64.0) / 65535.0,
            (512.0 * 64.0) / 65535.0,
            (512.0 * 64.0) / 65535.0,
        );
        assert!(black10.iter().all(|c| c.abs() < 1e-3));

        // Packed RGBA8 premultiplied vs straight alpha encodes PREMULTIPLIED_ALPHA in yuv_blue[3]
        // while keeping texture0[2..3] == 0.0 and flags0[1] == 0.0.
        for premul in [false, true] {
            let mut rgba = ExternalTextureLeaseDescriptor::new(
                102,
                1,
                ExternalTextureHandleKind::SameDeviceView,
                ExternalPixelFormat::Rgba8,
                512,
                512,
                0xABCD,
            );
            rgba.premultiplied_alpha = premul;
            let u = rgba.compute_shader_uniforms().expect("RGBA8 uniforms");
            assert_eq!(u.flags0, [0.0, 0.0, 0.0, 0.0]);
            assert_eq!(u.texture0[2], 0.0);
            assert_eq!(u.texture0[3], 0.0);
            assert_eq!(u.is_premultiplied_alpha(), premul);
            assert!(!u.is_hdr_pq());
        }

        // Origin bottom-left + rotation preserves center (0.5, 0.5) and flips V when unrotated.
        let center = p010_u.transform_uv(0.5, 0.5);
        assert!((center[0] - 0.5).abs() < 1e-6 && (center[1] - 0.5).abs() < 1e-6);
        let flip_v = compute_orientation_uv_transform(true, false, false, 0);
        assert!((flip_v[2] - 0.0).abs() < 1e-6 && (flip_v[5] - 1.0).abs() < 1e-6);
    }

    #[test]
    fn orientation_uv_transform_matches_cpp_s_times_r_for_all_rotation_and_flip_combinations() {
        // Exact C++ progpu_native_external_texture.cpp compose(S, R) reference implementation
        // using column-vector affine2d (m11, m12, m21, m22, m31, m32) converted to row-major
        // [m00, m01, tx, m10, m11, ty].
        fn cpp_compose(a: [f32; 6], b: [f32; 6]) -> [f32; 6] {
            let [a11, a12, a21, a22, a31, a32] = a;
            let [b11, b12, b21, b22, b31, b32] = b;
            [
                a11 * b11 + a21 * b12,
                a12 * b11 + a22 * b12,
                a11 * b21 + a21 * b22,
                a12 * b21 + a22 * b22,
                a11 * b31 + a21 * b32 + a31,
                a12 * b31 + a22 * b32 + a32,
            ]
        }

        fn cpp_compute_uv_transform(
            origin_bl: bool,
            flip_x: bool,
            flip_y: bool,
            rot: u8,
        ) -> [f32; 6] {
            let mut uv = match rot & 3 {
                1 => [0.0, -1.0, 1.0, 0.0, 0.0, 1.0],
                2 => [-1.0, 0.0, 0.0, -1.0, 1.0, 1.0],
                3 => [0.0, 1.0, -1.0, 0.0, 1.0, 0.0],
                _ => [1.0, 0.0, 0.0, 1.0, 0.0, 0.0],
            };
            if flip_x {
                uv = cpp_compose([-1.0, 0.0, 0.0, 1.0, 1.0, 0.0], uv);
            }
            if flip_y != origin_bl {
                uv = cpp_compose([1.0, 0.0, 0.0, -1.0, 0.0, 1.0], uv);
            }
            // Convert C++ (m11, m12, m21, m22, m31, m32) to Rust [m00, m01, tx, m10, m11, ty].
            [uv[0], uv[2], uv[4], uv[1], uv[3], uv[5]]
        }

        // Verify all 32 (origin_bottom_left, flip_x, flip_y, rotation_quarter_turns) combinations
        // (covering all 8 (rotation, flip) combinations and all origin-flip parity cases).
        for origin_bl in [false, true] {
            for flip_x in [false, true] {
                for flip_y in [false, true] {
                    for rot in 0u8..4u8 {
                        let rust_m =
                            compute_orientation_uv_transform(origin_bl, flip_x, flip_y, rot);
                        let cpp_m = cpp_compute_uv_transform(origin_bl, flip_x, flip_y, rot);
                        for (lane, (r_val, c_val)) in rust_m.iter().zip(cpp_m.iter()).enumerate() {
                            assert!(
                                (r_val - c_val).abs() < 1e-6,
                                "mismatch for origin_bl={origin_bl} flip_x={flip_x} flip_y={flip_y} rot={rot} lane={lane}: rust={rust_m:?} cpp={cpp_m:?}"
                            );
                        }
                        // Also verify sample point (0.25, 0.75) maps identically to WGSL apply_external_uv_orientation.
                        let (u, v) = (0.25f32, 0.75f32);
                        let rust_pt = [
                            rust_m[0] * u + rust_m[1] * v + rust_m[2],
                            rust_m[3] * u + rust_m[4] * v + rust_m[5],
                        ];
                        let mut wgsl_pt = match rot {
                            1 => [v, 1.0 - u],
                            2 => [1.0 - u, 1.0 - v],
                            3 => [1.0 - v, u],
                            _ => [u, v],
                        };
                        if flip_x {
                            wgsl_pt[0] = 1.0 - wgsl_pt[0];
                        }
                        if flip_y != origin_bl {
                            wgsl_pt[1] = 1.0 - wgsl_pt[1];
                        }
                        assert!(
                            (rust_pt[0] - wgsl_pt[0]).abs() < 1e-6
                                && (rust_pt[1] - wgsl_pt[1]).abs() < 1e-6,
                            "WGSL parity mismatch for origin_bl={origin_bl} flip_x={flip_x} flip_y={flip_y} rot={rot}: rust={rust_pt:?} wgsl={wgsl_pt:?}"
                        );
                    }
                }
            }
        }
    }

    #[test]
    fn external_texture_validation_and_retirement_tracker_fail_closed() {
        // Odd NV12 dimensions rejected.
        let bad_odd = ExternalTextureLeaseDescriptor::new(
            1,
            1,
            ExternalTextureHandleKind::IOSurface,
            ExternalPixelFormat::Nv12,
            1921,
            1080,
            0x1,
        );
        assert_eq!(
            bad_odd.validate(),
            Err(ExternalTextureValidationError::OddPlanarDimensions)
        );

        // Unfilterable planar on RGBA8 rejected.
        let mut bad_unfilterable = ExternalTextureLeaseDescriptor::new(
            1,
            1,
            ExternalTextureHandleKind::SameDeviceView,
            ExternalPixelFormat::Rgba8,
            64,
            64,
            0x1,
        );
        bad_unfilterable.unfilterable_planar = true;
        assert_eq!(
            bad_unfilterable.validate(),
            Err(ExternalTextureValidationError::InvalidUnfilterablePlanarFlag)
        );

        // KeyedMutex on non-DXGI handle rejected.
        let mut bad_km = ExternalTextureLeaseDescriptor::new(
            1,
            1,
            ExternalTextureHandleKind::IOSurface,
            ExternalPixelFormat::Bgra8,
            64,
            64,
            0x1,
        );
        bad_km.uses_keyed_mutex = true;
        assert_eq!(
            bad_km.validate(),
            Err(ExternalTextureValidationError::InvalidKeyedMutexConfiguration)
        );

        // Missing chroma on SameDeviceView NV12 rejected.
        let bad_sd_nv12 = ExternalTextureLeaseDescriptor::new(
            1,
            1,
            ExternalTextureHandleKind::SameDeviceView,
            ExternalPixelFormat::Nv12,
            64,
            64,
            0x1,
        );
        assert_eq!(
            bad_sd_nv12.validate(),
            Err(ExternalTextureValidationError::MissingChromaHandle)
        );

        // DMA-BUF missing fourcc rejected.
        let bad_dmabuf = ExternalTextureLeaseDescriptor::new(
            1,
            1,
            ExternalTextureHandleKind::DmaBuf,
            ExternalPixelFormat::Bgra8,
            64,
            64,
            0,
        );
        assert_eq!(
            bad_dmabuf.validate(),
            Err(ExternalTextureValidationError::InvalidDmaBufDescriptor)
        );

        // GPU access & retirement tracker state machine.
        let mut tracker = ExternalTextureLeaseTracker::new();
        assert!(tracker.is_retired(0));
        assert!(tracker.end_access(1).is_err());

        let fence = ExternalFenceDescriptor {
            kind: ExternalFenceKind::MetalSharedEvent,
            handle_or_fd: 0xABCD,
            signal_value: 4,
            timeout_ns: 0,
        };
        tracker.begin_access(fence).expect("begin_access succeeds");
        assert!(tracker.is_access_active());
        assert!(!tracker.is_retired(999));
        assert!(tracker.begin_access(fence).is_err());

        tracker.end_access(42).expect("end_access succeeds");
        assert!(!tracker.is_access_active());
        assert_eq!(tracker.last_submission_index(), 42);
        assert_eq!(tracker.access_count(), 1);
        assert!(!tracker.is_retired(41));
        assert!(tracker.is_retired(42));
        assert!(tracker.is_retired(100));
    }
}
