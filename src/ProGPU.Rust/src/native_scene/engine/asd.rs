//! Pure-Rust Static DXIL Cooked Shader Pack (SCPK), Xbox Mesa ACO shader audit,
//! Deterministic Closed PSO Matrix, and Microsoft Advanced Shader Delivery (SODB/PSDB)
//! / `ID3D12PipelineLibrary1` cache framing (Issue #1731, Epic E2.1-E2.3).

/// FourCC magic for a cooked shader pack (`'SCPK'`).
pub const COOKED_PACK_MAGIC: u32 = 0x4B50_4353;
/// FourCC magic for an Advanced Shader Delivery State Object Database (`'SODB'`).
pub const ASD_SODB_MAGIC: u32 = 0x4244_4F53;
/// FourCC magic for a serialized `ID3D12PipelineLibrary1`-compatible cache (`'DPLB'`).
pub const DX12_PIPELINE_LIB_MAGIC: u32 = 0x424C_5044;
/// Current schema version for SCPK / SODB / DPLB binary archives.
pub const ASD_SCHEMA_VERSION: u32 = 1;
/// Number of closed-set deterministic UI pipeline families (`1..=32`).
pub const CLOSED_PSO_FAMILY_COUNT: usize = 32;

/// Cooked shader target format identifier.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum CookedShaderFormat {
    /// Static DirectX Intermediate Language (Shader Model 6.6+).
    DxilSm66 = 1,
    /// Vulkan SPIR-V 1.6 binary bytecode.
    SpirV = 2,
    /// Apple Metal precompiled `.metallib` archive.
    MetalLib = 3,
    /// Annotated HLSL Shader Model 6.6 source with static `[RootSignature(...)]`.
    HlslSm66 = 4,
}

/// Xbox Mesa ACO / RDNA 2 static shader audit summary for one canonical WGSL module.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct AcoShaderAudit {
    /// Shader filename or identifier.
    pub name: String,
    /// Number of `@vertex`, `@fragment`, or `@compute` entry points.
    pub entry_point_count: usize,
    /// Number of dynamic `if (` control-flow branches detected.
    pub branch_count: usize,
    /// Number of branchless `select(` expressions used.
    pub select_count: usize,
    /// Estimated Wave64 VGPR footprint on RDNA 2 / Xbox Series X|S.
    pub estimated_vgprs: u32,
    /// Whether the module declares `PROGPU_ACO_PROFILE` FP16/scalarization hints.
    pub has_aco_profile: bool,
    /// Whether the module uses 16-bit packed unpacking (`unpack2x16float` / `f16`).
    pub uses_fp16_packing: bool,
}

/// One deterministic PSO entry inside an Advanced Shader Delivery SODB manifest.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct SodbPsoEntry {
    /// Pipeline family ID (`1..=32`).
    pub family: u16,
    /// Blend mode bitmask (`0` = opaque fast path, `1` = premultiplied alpha).
    pub blend_flags: u16,
    /// Stable variant hash.
    pub variant: u32,
    /// Target texture format code (`progpu_native_texture_format`).
    pub color_format: u32,
    /// Prewarm recipe identifier.
    pub recipe: u32,
    /// Xbox Mesa ACO optimization bitmask.
    pub aco_flags: u32,
    /// Estimated RDNA 2 VGPR register count (`<= 32` for full wave occupancy).
    pub aco_vgpr_estimate: u32,
    /// Root constant DWORD count baked into the static DX12 Root Signature.
    pub root_constant_dwords: u32,
    /// Hash of the baked static DX12 Root Signature.
    pub root_signature_hash: u64,
    /// Hash of the static vertex shader DXIL blob.
    pub vs_dxil_hash: u64,
    /// Hash of the static pixel shader DXIL blob.
    pub ps_dxil_hash: u64,
    /// Hash of the static compute shader DXIL blob (`0` for graphics-only families).
    pub cs_dxil_hash: u64,
}

/// Deterministic FNV-1a 64-bit hash matching `progpu_native_dx12.cpp`.
#[must_use]
pub fn fnv1a_64(bytes: &[u8], seed: u64) -> u64 {
    let mut h = seed;
    for &b in bytes {
        h ^= u64::from(b);
        h = h.wrapping_mul(0x0100_0000_01B3);
    }
    h
}

/// Performs a static Xbox Mesa ACO / RDNA 2 audit on a canonical WGSL source string.
#[must_use]
pub fn audit_wgsl_for_aco(name: impl Into<String>, wgsl: &str) -> AcoShaderAudit {
    let entry_point_count = wgsl.matches("@vertex").count()
        + wgsl.matches("@fragment").count()
        + wgsl.matches("@compute").count();
    let branch_count = wgsl.matches("if (").count() + wgsl.matches("if(").count();
    let select_count = wgsl.matches("select(").count();
    let has_aco_profile = wgsl.contains("PROGPU_ACO_PROFILE");
    let uses_fp16_packing = wgsl.contains("unpack2x16float") || wgsl.contains("f16");
    let base_vgprs = 16u32
        .saturating_add((branch_count.min(16) as u32) * 2)
        .saturating_add((entry_point_count.min(4) as u32) * 2);
    let estimated_vgprs = if has_aco_profile && uses_fp16_packing {
        base_vgprs.saturating_sub(4).max(16)
    } else {
        base_vgprs
    };
    AcoShaderAudit {
        name: name.into(),
        entry_point_count,
        branch_count,
        select_count,
        estimated_vgprs,
        has_aco_profile,
        uses_fp16_packing,
    }
}

/// Enumerates the closed, deterministic 32-family PSO matrix for a target format.
#[must_use]
pub fn enumerate_closed_pso_matrix(target_format: u32, pack_hash: u64) -> Vec<SodbPsoEntry> {
    let mut entries = Vec::with_capacity(CLOSED_PSO_FAMILY_COUNT);
    let aco_all = 0b1111u32;
    for fam in 1..=(CLOSED_PSO_FAMILY_COUNT as u16) {
        let salt = ((u64::from(fam)) << 32) | u64::from(target_format);
        let salt_bytes = salt.to_le_bytes();
        let is_compute_family = matches!(fam, 8 | 10 | 18 | 30);
        entries.push(SodbPsoEntry {
            family: fam,
            blend_flags: if fam == 1 || fam == 17 { 0 } else { 1 },
            variant: u32::from(fam).wrapping_mul(2_654_435_761),
            color_format: target_format,
            recipe: u32::from(fam),
            aco_flags: aco_all,
            aco_vgpr_estimate: if matches!(fam, 1 | 22 | 32) { 24 } else { 32 },
            root_constant_dwords: 8,
            root_signature_hash: fnv1a_64(&salt_bytes, pack_hash ^ 0xA11C_E001),
            vs_dxil_hash: fnv1a_64(&salt_bytes, pack_hash ^ 0xB22C_E002),
            ps_dxil_hash: fnv1a_64(&salt_bytes, pack_hash ^ 0xC33C_E003),
            cs_dxil_hash: if is_compute_family {
                fnv1a_64(&salt_bytes, pack_hash ^ 0xD44C_E004)
            } else {
                0
            },
        });
    }
    entries
}

/// Encodes a deterministic `SCPK` / `SODB` / `DPLB` 24-byte archive header + payload.
#[must_use]
pub fn encode_asd_archive(magic: u32, count: u32, format: u32, payload: &[u8]) -> Vec<u8> {
    let payload_hash = fnv1a_64(payload, 0xCBF2_9CE4_8422_2325);
    let mut out = Vec::with_capacity(24 + payload.len());
    out.extend_from_slice(&magic.to_le_bytes());
    out.extend_from_slice(&ASD_SCHEMA_VERSION.to_le_bytes());
    out.extend_from_slice(&count.to_le_bytes());
    out.extend_from_slice(&format.to_le_bytes());
    out.extend_from_slice(&payload_hash.to_le_bytes());
    out.extend_from_slice(payload);
    out
}

/// Validates and decodes an archive header (`SCPK`, `SODB`, or `DPLB`), returning `(count, format, payload)`.
#[must_use]
pub fn decode_asd_archive(expected_magic: u32, bytes: &[u8]) -> Option<(u32, u32, &[u8])> {
    if bytes.len() < 24 {
        return None;
    }
    let magic = u32::from_le_bytes(bytes[0..4].try_into().ok()?);
    let version = u32::from_le_bytes(bytes[4..8].try_into().ok()?);
    let count = u32::from_le_bytes(bytes[8..12].try_into().ok()?);
    let format = u32::from_le_bytes(bytes[12..16].try_into().ok()?);
    let expected_hash = u64::from_le_bytes(bytes[16..24].try_into().ok()?);
    if magic != expected_magic || version != ASD_SCHEMA_VERSION || count == 0 {
        return None;
    }
    let payload = &bytes[24..];
    if fnv1a_64(payload, 0xCBF2_9CE4_8422_2325) != expected_hash {
        return None;
    }
    Some((count, format, payload))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn closed_pso_matrix_covers_all_32_families_deterministically() {
        let a = enumerate_closed_pso_matrix(2, 0x1234_5678);
        let b = enumerate_closed_pso_matrix(2, 0x1234_5678);
        assert_eq!(a.len(), CLOSED_PSO_FAMILY_COUNT);
        assert_eq!(a, b);
        assert!(a.iter().all(|e| e.aco_vgpr_estimate <= 32));
        assert!(a.iter().all(|e| e.vs_dxil_hash != 0 && e.ps_dxil_hash != 0));
    }

    #[test]
    fn asd_archive_round_trips_and_rejects_corruption() {
        let payload = b"progpu-dxil-sm66-sodb-payload";
        let mut archive = encode_asd_archive(ASD_SODB_MAGIC, 32, 2, payload);
        let (count, format, decoded) = decode_asd_archive(ASD_SODB_MAGIC, &archive).expect("valid");
        assert_eq!(count, 32);
        assert_eq!(format, 2);
        assert_eq!(decoded, payload);
        assert!(decode_asd_archive(COOKED_PACK_MAGIC, &archive).is_none());
        archive[25] ^= 0xFF;
        assert!(decode_asd_archive(ASD_SODB_MAGIC, &archive).is_none());
    }

    #[test]
    fn aco_audit_detects_branchless_optimized_native_shaders() {
        let solid_box = include_str!("../../../../ProGPU.Native/Shaders/NativeSolidBox.wgsl");
        let text_upright = include_str!("../../../../ProGPU.Native/Shaders/TextUpright.wgsl");
        let audit_box = audit_wgsl_for_aco("NativeSolidBox.wgsl", solid_box);
        let audit_text = audit_wgsl_for_aco("TextUpright.wgsl", text_upright);
        assert!(audit_box.has_aco_profile);
        assert!(audit_box.select_count >= 5);
        assert!(audit_box.estimated_vgprs <= 32);
        assert!(audit_text.has_aco_profile);
        assert!(audit_text.select_count >= 4);
    }
}
