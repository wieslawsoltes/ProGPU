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
            y + 1.402_000 * cr,
            y - 0.344_136 * cb - 0.714_136 * cr,
            y + 1.772_000 * cb,
        ],
        VideoColorMatrix::Bt709 => [
            y + 1.574_800 * cr,
            y - 0.187_324 * cb - 0.468_124 * cr,
            y + 1.855_600 * cb,
        ],
        VideoColorMatrix::Bt2020 => [
            y + 1.474_600 * cr,
            y - 0.164_553 * cb - 0.571_353 * cr,
            y + 1.881_400 * cb,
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
}
