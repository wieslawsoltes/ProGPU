//! Zero-dependency glTF 2.0 (`.gltf` JSON + data/external URI and `.glb` binary container)
//! loader producing [`CadViewportScene`] meshes, PBR materials, textures, and instances.
//!
//! Supports Metallic-Roughness PBR, normal/occlusion/emissive maps, glTF 2.0 sparse accessors,
//! TriangleList / TriangleStrip / TriangleFan topologies, `EXT_mesh_gpu_instancing`,
//! `KHR_materials_transmission`, `KHR_materials_clearcoat`, `KHR_materials_ior`,
//! `KHR_materials_emissive_strength`, `KHR_materials_unlit`, and `KHR_texture_transform`.

use super::{
    CadAlphaMode, CadInstanceData, CadInstanceFlags, CadMeshData, CadPbrMaterial, CadTextureImage,
    CadTextureUvTransform, CadViewportScene, build_mesh_data, mat4_from_quaternion, mat4_identity,
    mat4_mul, mat4_scale, mat4_translation,
};
use std::collections::HashMap;
use std::path::Path;

const GLB_MAGIC: u32 = 0x4654_6C67; // "glTF"
const GLB_CHUNK_JSON: u32 = 0x4E4F_534A; // "JSON"
const GLB_CHUNK_BIN: u32 = 0x004E_4942; // "BIN\0"

/// Error returned while parsing a glTF 2.0 or GLB payload.
#[derive(Debug, thiserror::Error)]
pub enum GltfLoadError {
    /// Binary GLB header or chunk structure is malformed or unsupported.
    #[error("invalid GLB container: {0}")]
    InvalidGlb(&'static str),
    /// JSON syntax or schema error.
    #[error("invalid glTF JSON: {0}")]
    InvalidJson(String),
    /// Malformed base64 data URI or unresolved external URI.
    #[error("invalid glTF resource URI: {0}")]
    InvalidUri(String),
    /// Accessor or buffer view bounds/type error.
    #[error("invalid glTF accessor: {0}")]
    InvalidAccessor(&'static str),
    /// Filesystem I/O error when loading a `.gltf` or `.glb` file from disk.
    #[error("glTF I/O error: {0}")]
    Io(#[from] std::io::Error),
}

/// Loads a glTF 2.0 (`.gltf` with external `.bin`/image files or data URIs) or binary `.glb`
/// file from disk into a [`CadViewportScene`].
pub fn load_gltf_file(path: impl AsRef<Path>) -> Result<CadViewportScene, GltfLoadError> {
    let path = path.as_ref();
    let bytes = std::fs::read(path)?;
    load_gltf_bytes_with_base_dir(&bytes, path.parent())
}

/// Loads a glTF 2.0 (`.gltf` UTF-8 JSON with data URIs) or binary `.glb` payload into a
/// [`CadViewportScene`] containing packed meshes, PBR materials, decoded RGBA8 textures,
/// and GPU instances preserving the glTF node hierarchy.
pub fn load_gltf_bytes(data: &[u8]) -> Result<CadViewportScene, GltfLoadError> {
    load_gltf_bytes_with_base_dir(data, None)
}

/// Loads a glTF 2.0 or binary `.glb` payload using `base_dir` to resolve external relative
/// buffer and image URIs.
pub fn load_gltf_bytes_with_base_dir(
    data: &[u8],
    base_dir: Option<&Path>,
) -> Result<CadViewportScene, GltfLoadError> {
    if data.len() >= 12 && u32::from_le_bytes(data[0..4].try_into().unwrap()) == GLB_MAGIC {
        let version = u32::from_le_bytes(data[4..8].try_into().unwrap());
        if version != 2 {
            return Err(GltfLoadError::InvalidGlb("only glTF 2.0 GLB is supported"));
        }
        let total_len = u32::from_le_bytes(data[8..12].try_into().unwrap()) as usize;
        let limit = total_len.min(data.len());
        let mut offset = 12usize;
        let mut json_bytes: Option<&[u8]> = None;
        let mut bin_bytes: Option<&[u8]> = None;

        while offset + 8 <= limit {
            let chunk_len =
                u32::from_le_bytes(data[offset..offset + 4].try_into().unwrap()) as usize;
            let chunk_type = u32::from_le_bytes(data[offset + 4..offset + 8].try_into().unwrap());
            offset += 8;
            if offset + chunk_len > limit {
                return Err(GltfLoadError::InvalidGlb("truncated GLB chunk"));
            }
            let payload = &data[offset..offset + chunk_len];
            if chunk_type == GLB_CHUNK_JSON && json_bytes.is_none() {
                json_bytes = Some(payload);
            } else if chunk_type == GLB_CHUNK_BIN && bin_bytes.is_none() {
                bin_bytes = Some(payload);
            }
            offset += chunk_len;
        }

        let json_str =
            std::str::from_utf8(json_bytes.ok_or(GltfLoadError::InvalidGlb("missing JSON chunk"))?)
                .map_err(|e| GltfLoadError::InvalidJson(e.to_string()))?
                .trim_end_matches(['\0', ' ']);

        parse_gltf_json(json_str, bin_bytes, base_dir)
    } else {
        let json_str =
            std::str::from_utf8(data).map_err(|e| GltfLoadError::InvalidJson(e.to_string()))?;
        parse_gltf_json(json_str, None, base_dir)
    }
}

fn parse_gltf_json(
    json: &str,
    glb_bin: Option<&[u8]>,
    base_dir: Option<&Path>,
) -> Result<CadViewportScene, GltfLoadError> {
    let root = JsonParser::new(json).parse_value()?;
    let mut scene = CadViewportScene::default();

    // 1. Buffers
    let mut buffers: Vec<Vec<u8>> = Vec::new();
    if let Some(arr) = root.get("buffers").and_then(JsonValue::as_array) {
        for (idx, buf) in arr.iter().enumerate() {
            if let Some(uri) = buf.get("uri").and_then(JsonValue::as_str) {
                buffers.push(resolve_uri_bytes(uri, base_dir)?);
            } else if idx == 0 {
                if let Some(bin) = glb_bin {
                    buffers.push(bin.to_vec());
                } else {
                    let len = buf
                        .get("byteLength")
                        .and_then(JsonValue::as_usize)
                        .unwrap_or(0);
                    buffers.push(vec![0u8; len]);
                }
            } else {
                let len = buf
                    .get("byteLength")
                    .and_then(JsonValue::as_usize)
                    .unwrap_or(0);
                buffers.push(vec![0u8; len]);
            }
        }
    }

    // 2. BufferViews
    #[derive(Clone, Copy)]
    struct BufferView {
        buffer: usize,
        byte_offset: usize,
        byte_length: usize,
        byte_stride: usize,
    }
    let mut buffer_views = Vec::new();
    if let Some(arr) = root.get("bufferViews").and_then(JsonValue::as_array) {
        for bv in arr {
            buffer_views.push(BufferView {
                buffer: bv.get("buffer").and_then(JsonValue::as_usize).unwrap_or(0),
                byte_offset: bv
                    .get("byteOffset")
                    .and_then(JsonValue::as_usize)
                    .unwrap_or(0),
                byte_length: bv
                    .get("byteLength")
                    .and_then(JsonValue::as_usize)
                    .unwrap_or(0),
                byte_stride: bv
                    .get("byteStride")
                    .and_then(JsonValue::as_usize)
                    .unwrap_or(0),
            });
        }
    }

    // 3. Accessors (including optional glTF 2.0 sparse overrides)
    #[derive(Clone, Copy)]
    struct SparseAccessor {
        count: usize,
        indices_bv: usize,
        indices_byte_offset: usize,
        indices_component_type: u32,
        values_bv: usize,
        values_byte_offset: usize,
    }
    struct Accessor<'a> {
        buffer_view: Option<usize>,
        byte_offset: usize,
        component_type: u32,
        count: usize,
        kind: &'a str,
        normalized: bool,
        sparse: Option<SparseAccessor>,
    }
    let mut accessors = Vec::new();
    if let Some(arr) = root.get("accessors").and_then(JsonValue::as_array) {
        for acc in arr {
            let sparse = acc.get("sparse").and_then(|sp| {
                let count = sp.get("count").and_then(JsonValue::as_usize)?;
                let idx_obj = sp.get("indices")?;
                let val_obj = sp.get("values")?;
                Some(SparseAccessor {
                    count,
                    indices_bv: idx_obj.get("bufferView").and_then(JsonValue::as_usize)?,
                    indices_byte_offset: idx_obj
                        .get("byteOffset")
                        .and_then(JsonValue::as_usize)
                        .unwrap_or(0),
                    indices_component_type: idx_obj
                        .get("componentType")
                        .and_then(JsonValue::as_u32)
                        .unwrap_or(5123),
                    values_bv: val_obj.get("bufferView").and_then(JsonValue::as_usize)?,
                    values_byte_offset: val_obj
                        .get("byteOffset")
                        .and_then(JsonValue::as_usize)
                        .unwrap_or(0),
                })
            });

            accessors.push(Accessor {
                buffer_view: acc.get("bufferView").and_then(JsonValue::as_usize),
                byte_offset: acc
                    .get("byteOffset")
                    .and_then(JsonValue::as_usize)
                    .unwrap_or(0),
                component_type: acc
                    .get("componentType")
                    .and_then(JsonValue::as_u32)
                    .unwrap_or(5126),
                count: acc.get("count").and_then(JsonValue::as_usize).unwrap_or(0),
                kind: acc
                    .get("type")
                    .and_then(JsonValue::as_str)
                    .unwrap_or("SCALAR"),
                normalized: acc
                    .get("normalized")
                    .and_then(JsonValue::as_bool)
                    .unwrap_or(false),
                sparse,
            });
        }
    }

    let comp_byte_size = |comp_type: u32| -> Result<usize, GltfLoadError> {
        match comp_type {
            5120 | 5121 => Ok(1),
            5122 | 5123 => Ok(2),
            5125 | 5126 => Ok(4),
            _ => Err(GltfLoadError::InvalidAccessor("unsupported componentType")),
        }
    };

    let read_accessor_slice = |acc: &Accessor<'_>| -> Result<(&[u8], usize, usize), GltfLoadError> {
        let comp_size = comp_byte_size(acc.component_type)?;
        let comp_count = match acc.kind {
            "SCALAR" => 1,
            "VEC2" => 2,
            "VEC3" => 3,
            "VEC4" => 4,
            _ => return Err(GltfLoadError::InvalidAccessor("unsupported accessor type")),
        };
        let Some(bv_idx) = acc.buffer_view else {
            return Ok((&[], comp_size * comp_count, comp_size));
        };
        let bv = buffer_views
            .get(bv_idx)
            .ok_or(GltfLoadError::InvalidAccessor("bufferView out of bounds"))?;
        let buf = buffers
            .get(bv.buffer)
            .ok_or(GltfLoadError::InvalidAccessor("buffer out of bounds"))?;
        let start = bv.byte_offset + acc.byte_offset;
        if start > buf.len() {
            return Err(GltfLoadError::InvalidAccessor(
                "accessor offset out of bounds",
            ));
        }
        let stride = if bv.byte_stride > 0 {
            bv.byte_stride
        } else {
            comp_size * comp_count
        };
        Ok((&buf[start..], stride, comp_size))
    };

    let slice_sparse = |sp: SparseAccessor| -> Result<(&[u8], usize, &[u8]), GltfLoadError> {
        let idx_cs = comp_byte_size(sp.indices_component_type)?;
        let idx_bv = buffer_views
            .get(sp.indices_bv)
            .ok_or(GltfLoadError::InvalidAccessor(
                "sparse indices bufferView out of bounds",
            ))?;
        let val_bv = buffer_views
            .get(sp.values_bv)
            .ok_or(GltfLoadError::InvalidAccessor(
                "sparse values bufferView out of bounds",
            ))?;
        let idx_buf = buffers
            .get(idx_bv.buffer)
            .ok_or(GltfLoadError::InvalidAccessor(
                "sparse indices buffer out of bounds",
            ))?;
        let val_buf = buffers
            .get(val_bv.buffer)
            .ok_or(GltfLoadError::InvalidAccessor(
                "sparse values buffer out of bounds",
            ))?;
        let idx_start = idx_bv.byte_offset + sp.indices_byte_offset;
        let val_start = val_bv.byte_offset + sp.values_byte_offset;
        if idx_start > idx_buf.len() || val_start > val_buf.len() {
            return Err(GltfLoadError::InvalidAccessor(
                "sparse accessor offset out of bounds",
            ));
        }
        Ok((&idx_buf[idx_start..], idx_cs, &val_buf[val_start..]))
    };

    let read_f32 = |bytes: &[u8], comp_type: u32, normalized: bool| -> f32 {
        match comp_type {
            5126 if bytes.len() >= 4 => f32::from_le_bytes(bytes[0..4].try_into().unwrap()),
            5120 if !bytes.is_empty() => {
                let v = bytes[0] as i8 as f32;
                if normalized { (v / 127.0).max(-1.0) } else { v }
            }
            5121 if !bytes.is_empty() => {
                let v = bytes[0] as f32;
                if normalized { v / 255.0 } else { v }
            }
            5122 if bytes.len() >= 2 => {
                let v = i16::from_le_bytes(bytes[0..2].try_into().unwrap()) as f32;
                if normalized {
                    (v / 32767.0).max(-1.0)
                } else {
                    v
                }
            }
            5123 if bytes.len() >= 2 => {
                let v = u16::from_le_bytes(bytes[0..2].try_into().unwrap()) as f32;
                if normalized { v / 65535.0 } else { v }
            }
            5125 if bytes.len() >= 4 => u32::from_le_bytes(bytes[0..4].try_into().unwrap()) as f32,
            _ => 0.0,
        }
    };

    let read_u32 = |bytes: &[u8], comp_type: u32| -> u32 {
        match comp_type {
            5120 if !bytes.is_empty() => (bytes[0] as i8).max(0) as u32,
            5121 if !bytes.is_empty() => u32::from(bytes[0]),
            5122 if bytes.len() >= 2 => {
                i16::from_le_bytes(bytes[0..2].try_into().unwrap()).max(0) as u32
            }
            5123 if bytes.len() >= 2 => {
                u32::from(u16::from_le_bytes(bytes[0..2].try_into().unwrap()))
            }
            5125 if bytes.len() >= 4 => u32::from_le_bytes(bytes[0..4].try_into().unwrap()),
            5126 if bytes.len() >= 4 => f32::from_le_bytes(bytes[0..4].try_into().unwrap())
                .round()
                .max(0.0) as u32,
            _ => 0,
        }
    };

    let read_vec2s = |acc_idx: usize| -> Result<Vec<[f32; 2]>, GltfLoadError> {
        let acc = accessors
            .get(acc_idx)
            .ok_or(GltfLoadError::InvalidAccessor("accessor out of bounds"))?;
        let (src, stride, cs) = read_accessor_slice(acc)?;
        let mut out = vec![[0.0; 2]; acc.count];
        if !src.is_empty() {
            for (i, dst) in out.iter_mut().enumerate() {
                let o = i * stride;
                if o + cs * 2 <= src.len() {
                    dst[0] = read_f32(&src[o..], acc.component_type, acc.normalized);
                    dst[1] = read_f32(&src[o + cs..], acc.component_type, acc.normalized);
                }
            }
        }
        if let Some(sp) = acc.sparse {
            let (idx_src, idx_cs, val_src) = slice_sparse(sp)?;
            let val_stride = cs * 2;
            for s in 0..sp.count {
                let io = s * idx_cs;
                let vo = s * val_stride;
                if io + idx_cs <= idx_src.len() && vo + val_stride <= val_src.len() {
                    let target = read_u32(&idx_src[io..], sp.indices_component_type) as usize;
                    if let Some(dst) = out.get_mut(target) {
                        dst[0] = read_f32(&val_src[vo..], acc.component_type, acc.normalized);
                        dst[1] = read_f32(&val_src[vo + cs..], acc.component_type, acc.normalized);
                    }
                }
            }
        }
        Ok(out)
    };

    let read_vec3s = |acc_idx: usize| -> Result<Vec<[f32; 3]>, GltfLoadError> {
        let acc = accessors
            .get(acc_idx)
            .ok_or(GltfLoadError::InvalidAccessor("accessor out of bounds"))?;
        let (src, stride, cs) = read_accessor_slice(acc)?;
        let mut out = vec![[0.0; 3]; acc.count];
        if !src.is_empty() {
            for (i, dst) in out.iter_mut().enumerate() {
                let o = i * stride;
                if o + cs * 3 <= src.len() {
                    dst[0] = read_f32(&src[o..], acc.component_type, acc.normalized);
                    dst[1] = read_f32(&src[o + cs..], acc.component_type, acc.normalized);
                    dst[2] = read_f32(&src[o + cs * 2..], acc.component_type, acc.normalized);
                }
            }
        }
        if let Some(sp) = acc.sparse {
            let (idx_src, idx_cs, val_src) = slice_sparse(sp)?;
            let val_stride = cs * 3;
            for s in 0..sp.count {
                let io = s * idx_cs;
                let vo = s * val_stride;
                if io + idx_cs <= idx_src.len() && vo + val_stride <= val_src.len() {
                    let target = read_u32(&idx_src[io..], sp.indices_component_type) as usize;
                    if let Some(dst) = out.get_mut(target) {
                        dst[0] = read_f32(&val_src[vo..], acc.component_type, acc.normalized);
                        dst[1] = read_f32(&val_src[vo + cs..], acc.component_type, acc.normalized);
                        dst[2] =
                            read_f32(&val_src[vo + cs * 2..], acc.component_type, acc.normalized);
                    }
                }
            }
        }
        Ok(out)
    };

    let read_vec4s = |acc_idx: usize| -> Result<Vec<[f32; 4]>, GltfLoadError> {
        let acc = accessors
            .get(acc_idx)
            .ok_or(GltfLoadError::InvalidAccessor("accessor out of bounds"))?;
        let (src, stride, cs) = read_accessor_slice(acc)?;
        let mut out = vec![[0.0, 0.0, 0.0, 1.0]; acc.count];
        let comps = if acc.kind == "VEC3" { 3 } else { 4 };
        if !src.is_empty() {
            for (i, dst) in out.iter_mut().enumerate() {
                let o = i * stride;
                if o + cs * comps <= src.len() {
                    dst[0] = read_f32(&src[o..], acc.component_type, acc.normalized);
                    dst[1] = read_f32(&src[o + cs..], acc.component_type, acc.normalized);
                    dst[2] = read_f32(&src[o + cs * 2..], acc.component_type, acc.normalized);
                    if comps == 4 {
                        dst[3] = read_f32(&src[o + cs * 3..], acc.component_type, acc.normalized);
                    }
                }
            }
        }
        if let Some(sp) = acc.sparse {
            let (idx_src, idx_cs, val_src) = slice_sparse(sp)?;
            let val_stride = cs * comps;
            for s in 0..sp.count {
                let io = s * idx_cs;
                let vo = s * val_stride;
                if io + idx_cs <= idx_src.len() && vo + val_stride <= val_src.len() {
                    let target = read_u32(&idx_src[io..], sp.indices_component_type) as usize;
                    if let Some(dst) = out.get_mut(target) {
                        dst[0] = read_f32(&val_src[vo..], acc.component_type, acc.normalized);
                        dst[1] = read_f32(&val_src[vo + cs..], acc.component_type, acc.normalized);
                        dst[2] =
                            read_f32(&val_src[vo + cs * 2..], acc.component_type, acc.normalized);
                        if comps == 4 {
                            dst[3] = read_f32(
                                &val_src[vo + cs * 3..],
                                acc.component_type,
                                acc.normalized,
                            );
                        }
                    }
                }
            }
        }
        Ok(out)
    };

    let read_indices = |acc_idx: usize| -> Result<Vec<u32>, GltfLoadError> {
        let acc = accessors
            .get(acc_idx)
            .ok_or(GltfLoadError::InvalidAccessor(
                "index accessor out of bounds",
            ))?;
        let (src, stride, cs) = read_accessor_slice(acc)?;
        let mut out = vec![0u32; acc.count];
        if !src.is_empty() {
            for (i, dst) in out.iter_mut().enumerate() {
                let o = i * stride;
                if o + cs <= src.len() {
                    *dst = read_u32(&src[o..], acc.component_type);
                }
            }
        }
        if let Some(sp) = acc.sparse {
            let (idx_src, idx_cs, val_src) = slice_sparse(sp)?;
            for s in 0..sp.count {
                let io = s * idx_cs;
                let vo = s * cs;
                if io + idx_cs <= idx_src.len() && vo + cs <= val_src.len() {
                    let target = read_u32(&idx_src[io..], sp.indices_component_type) as usize;
                    if let Some(dst) = out.get_mut(target) {
                        *dst = read_u32(&val_src[vo..], acc.component_type);
                    }
                }
            }
        }
        Ok(out)
    };

    // 4. Images & textures
    let mut decoded_images: Vec<Option<CadTextureImage>> = Vec::new();
    if let Some(images) = root.get("images").and_then(JsonValue::as_array) {
        for img in images {
            let raw = if let Some(uri) = img.get("uri").and_then(JsonValue::as_str) {
                resolve_uri_bytes(uri, base_dir).ok()
            } else if let Some(bv_idx) = img.get("bufferView").and_then(JsonValue::as_usize) {
                buffer_views.get(bv_idx).and_then(|bv| {
                    buffers.get(bv.buffer).and_then(|b| {
                        b.get(bv.byte_offset..bv.byte_offset.saturating_add(bv.byte_length))
                            .map(|s| s.to_vec())
                    })
                })
            } else {
                None
            };
            let decoded = raw.and_then(|bytes| {
                image::load_from_memory(&bytes).ok().map(|img| {
                    let rgba = img.to_rgba8();
                    let (w, h) = rgba.dimensions();
                    CadTextureImage {
                        rgba: rgba.into_raw(),
                        width: w,
                        height: h,
                        is_srgb: true,
                    }
                })
            });
            decoded_images.push(decoded);
        }
    }

    let mut tex_to_scene_idx: Vec<Option<usize>> = Vec::new();
    if let Some(textures) = root.get("textures").and_then(JsonValue::as_array) {
        for tex in textures {
            let src = tex.get("source").and_then(JsonValue::as_usize);
            let mapped = src
                .and_then(|s| decoded_images.get(s).and_then(|opt| opt.clone()))
                .map(|img| {
                    let idx = scene.textures.len();
                    scene.textures.push(img);
                    idx
                });
            tex_to_scene_idx.push(mapped);
        }
    }

    let parse_tex_info = |val: &JsonValue| -> (Option<usize>, CadTextureUvTransform) {
        let idx = val
            .get("index")
            .and_then(JsonValue::as_usize)
            .and_then(|i| tex_to_scene_idx.get(i).copied().flatten());
        let mut uv = CadTextureUvTransform {
            tex_coord: val.get("texCoord").and_then(JsonValue::as_u32).unwrap_or(0),
            ..Default::default()
        };
        if let Some(xform) = val
            .get("extensions")
            .and_then(|e| e.get("KHR_texture_transform"))
        {
            if let Some(off) = xform.get("offset").and_then(JsonValue::as_f32_array2) {
                uv.offset = off;
            }
            if let Some(sc) = xform.get("scale").and_then(JsonValue::as_f32_array2) {
                uv.scale = sc;
            }
            if let Some(rot) = xform.get("rotation").and_then(JsonValue::as_f32) {
                uv.rotation = rot;
            }
            if let Some(tc) = xform.get("texCoord").and_then(JsonValue::as_u32) {
                uv.tex_coord = tc;
            }
        }
        (idx, uv)
    };

    // 5. Materials (glTF 2.0 spec default metallicFactor=1.0, roughnessFactor=1.0)
    if let Some(materials) = root.get("materials").and_then(JsonValue::as_array) {
        for m in materials {
            let mut mat = CadPbrMaterial {
                metallic_factor: 1.0,
                roughness_factor: 1.0,
                double_sided: m
                    .get("doubleSided")
                    .and_then(JsonValue::as_bool)
                    .unwrap_or(false),
                alpha_cutoff: m
                    .get("alphaCutoff")
                    .and_then(JsonValue::as_f32)
                    .unwrap_or(0.5),
                ..Default::default()
            };
            if let Some(am) = m.get("alphaMode").and_then(JsonValue::as_str) {
                mat.alpha_mode = match am {
                    "MASK" => CadAlphaMode::Mask,
                    "BLEND" => CadAlphaMode::Blend,
                    _ => CadAlphaMode::Opaque,
                };
            }
            if let Some(mr) = m.get("pbrMetallicRoughness") {
                if let Some(bcf) = mr.get("baseColorFactor").and_then(JsonValue::as_f32_array4) {
                    mat.base_color_factor = bcf;
                }
                if let Some(mf) = mr.get("metallicFactor").and_then(JsonValue::as_f32) {
                    mat.metallic_factor = mf;
                }
                if let Some(rf) = mr.get("roughnessFactor").and_then(JsonValue::as_f32) {
                    mat.roughness_factor = rf;
                }
                if let Some(bct) = mr.get("baseColorTexture") {
                    let (idx, uv) = parse_tex_info(bct);
                    mat.base_color_texture = idx;
                    mat.base_color_uv = uv;
                }
                if let Some(mrt) = mr.get("metallicRoughnessTexture") {
                    let (idx, uv) = parse_tex_info(mrt);
                    mat.metallic_roughness_texture = idx;
                    mat.metallic_roughness_uv = uv;
                }
            }
            if let Some(nt) = m.get("normalTexture") {
                let (idx, uv) = parse_tex_info(nt);
                mat.normal_texture = idx;
                mat.normal_uv = uv;
                if let Some(s) = nt.get("scale").and_then(JsonValue::as_f32) {
                    mat.normal_scale = s;
                }
            }
            if let Some(ot) = m.get("occlusionTexture") {
                let (idx, uv) = parse_tex_info(ot);
                mat.occlusion_texture = idx;
                mat.occlusion_uv = uv;
                if let Some(s) = ot.get("strength").and_then(JsonValue::as_f32) {
                    mat.occlusion_strength = s;
                }
            }
            if let Some(ef) = m.get("emissiveFactor").and_then(JsonValue::as_f32_array3) {
                mat.emissive_factor = ef;
            }
            if let Some(et) = m.get("emissiveTexture") {
                let (idx, uv) = parse_tex_info(et);
                mat.emissive_texture = idx;
                mat.emissive_uv = uv;
            }
            if let Some(ext) = m.get("extensions") {
                if let Some(cc) = ext.get("KHR_materials_clearcoat") {
                    if let Some(v) = cc.get("clearcoatFactor").and_then(JsonValue::as_f32) {
                        mat.clearcoat_factor = v;
                    }
                    if let Some(v) = cc
                        .get("clearcoatRoughnessFactor")
                        .and_then(JsonValue::as_f32)
                    {
                        mat.clearcoat_roughness = v;
                    }
                }
                if let Some(ior) = ext
                    .get("KHR_materials_ior")
                    .and_then(|e| e.get("ior"))
                    .and_then(JsonValue::as_f32)
                {
                    mat.ior = ior;
                }
                if let Some(es) = ext
                    .get("KHR_materials_emissive_strength")
                    .and_then(|e| e.get("emissiveStrength"))
                    .and_then(JsonValue::as_f32)
                {
                    mat.emissive_strength = es;
                }
                if let Some(tf) = ext
                    .get("KHR_materials_transmission")
                    .and_then(|e| e.get("transmissionFactor"))
                    .and_then(JsonValue::as_f32)
                {
                    mat.transmission_factor = tf.clamp(0.0, 1.0);
                    if mat.transmission_factor > 0.001 {
                        mat.alpha_mode = CadAlphaMode::Blend;
                        mat.double_sided = true;
                    }
                }
                if ext.get("KHR_materials_unlit").is_some() {
                    mat.unlit = true;
                }
            }
            scene.materials.push(mat);
        }
    }
    if scene.materials.is_empty() {
        scene.materials.push(CadPbrMaterial::default());
    }

    // 6. Meshes -> flattened (mesh_idx -> Vec<(scene_mesh_idx, mat_idx)>)
    let mut mesh_prims: Vec<Vec<(usize, usize)>> = Vec::new();
    if let Some(meshes) = root.get("meshes").and_then(JsonValue::as_array) {
        for mesh in meshes {
            let mut prims = Vec::new();
            if let Some(p_arr) = mesh.get("primitives").and_then(JsonValue::as_array) {
                for prim in p_arr {
                    let mode = prim.get("mode").and_then(JsonValue::as_u32).unwrap_or(4);
                    if !matches!(mode, 4..=6) {
                        continue;
                    }
                    let Some(attrs) = prim.get("attributes") else {
                        continue;
                    };
                    let Some(pos_acc) = attrs.get("POSITION").and_then(JsonValue::as_usize) else {
                        continue;
                    };
                    let positions = read_vec3s(pos_acc)?;
                    if positions.is_empty() {
                        continue;
                    }
                    let normals = match attrs.get("NORMAL").and_then(JsonValue::as_usize) {
                        Some(idx) => Some(read_vec3s(idx)?),
                        None => None,
                    };
                    let tangents = match attrs.get("TANGENT").and_then(JsonValue::as_usize) {
                        Some(idx) => Some(read_vec4s(idx)?),
                        None => None,
                    };
                    let uv0 = match attrs.get("TEXCOORD_0").and_then(JsonValue::as_usize) {
                        Some(idx) => Some(read_vec2s(idx)?),
                        None => None,
                    };
                    let uv1 = match attrs.get("TEXCOORD_1").and_then(JsonValue::as_usize) {
                        Some(idx) => Some(read_vec2s(idx)?),
                        None => None,
                    };
                    let colors = match attrs.get("COLOR_0").and_then(JsonValue::as_usize) {
                        Some(idx) => Some(read_vec4s(idx)?),
                        None => None,
                    };
                    let raw_indices = match prim.get("indices").and_then(JsonValue::as_usize) {
                        Some(idx) => read_indices(idx)?,
                        None => (0..positions.len() as u32).collect(),
                    };
                    let indices = convert_topology_to_triangles(&raw_indices, mode);
                    let mat_idx = prim
                        .get("material")
                        .and_then(JsonValue::as_usize)
                        .filter(|&i| i < scene.materials.len())
                        .unwrap_or(0);
                    let double_sided = scene.materials[mat_idx].double_sided;
                    let cad_mesh: CadMeshData = build_mesh_data(
                        &positions,
                        &indices,
                        normals.as_deref(),
                        tangents.as_deref(),
                        uv0.as_deref(),
                        uv1.as_deref(),
                        colors.as_deref(),
                        None,
                        None,
                        double_sided,
                        true,
                    );
                    let scene_mesh_idx = scene.meshes.len();
                    scene.meshes.push(cad_mesh);
                    prims.push((scene_mesh_idx, mat_idx));
                }
            }
            mesh_prims.push(prims);
        }
    }

    // 7. Nodes & Scene traversal (with EXT_mesh_gpu_instancing + cycle-safe root fallback)
    let nodes = root
        .get("nodes")
        .and_then(JsonValue::as_array)
        .map(Vec::as_slice)
        .unwrap_or(&[]);

    // Pre-decode EXT_mesh_gpu_instancing per node so traversal stays cleanly recursive.
    type NodeGpuInstances = Option<Vec<([[f32; 4]; 4], u32)>>;
    let mut node_gpu_instances: Vec<NodeGpuInstances> = Vec::with_capacity(nodes.len());
    for (node_idx, node) in nodes.iter().enumerate() {
        let mut decoded = None;
        if let Some(inst_attrs) = node
            .get("extensions")
            .and_then(|e| e.get("EXT_mesh_gpu_instancing"))
            .and_then(|g| g.get("attributes"))
        {
            let translations = match inst_attrs.get("TRANSLATION").and_then(JsonValue::as_usize) {
                Some(idx) => Some(read_vec3s(idx)?),
                None => None,
            };
            let rotations = match inst_attrs.get("ROTATION").and_then(JsonValue::as_usize) {
                Some(idx) => Some(read_vec4s(idx)?),
                None => None,
            };
            let scales = match inst_attrs.get("SCALE").and_then(JsonValue::as_usize) {
                Some(idx) => Some(read_vec3s(idx)?),
                None => None,
            };
            let ids = match inst_attrs
                .get("_ID")
                .or_else(|| inst_attrs.get("_FEATURE_ID_0"))
                .and_then(JsonValue::as_usize)
            {
                Some(idx) => Some(read_indices(idx)?),
                None => None,
            };
            let count = translations
                .as_ref()
                .map(Vec::len)
                .or_else(|| rotations.as_ref().map(Vec::len))
                .or_else(|| scales.as_ref().map(Vec::len))
                .or_else(|| ids.as_ref().map(Vec::len))
                .unwrap_or(0);
            if count > 0 {
                let mut entries = Vec::with_capacity(count);
                for k in 0..count {
                    let t = translations
                        .as_ref()
                        .and_then(|v| v.get(k).copied())
                        .unwrap_or([0.0, 0.0, 0.0]);
                    let s = scales
                        .as_ref()
                        .and_then(|v| v.get(k).copied())
                        .unwrap_or([1.0, 1.0, 1.0]);
                    let r = rotations
                        .as_ref()
                        .and_then(|v| v.get(k).copied())
                        .unwrap_or([0.0, 0.0, 0.0, 1.0]);
                    let m = mat4_mul(
                        mat4_mul(mat4_scale(s[0], s[1], s[2]), mat4_from_quaternion(r)),
                        mat4_translation(t[0], t[1], t[2]),
                    );
                    let id = ids
                        .as_ref()
                        .and_then(|v| v.get(k).copied())
                        .filter(|&id| id != 0)
                        .unwrap_or((node_idx * 1024 + k + 1) as u32);
                    entries.push((m, id));
                }
                decoded = Some(entries);
            }
        }
        node_gpu_instances.push(decoded);
    }

    fn traverse_node(
        node_idx: usize,
        parent: [[f32; 4]; 4],
        nodes: &[JsonValue],
        node_gpu_instances: &[NodeGpuInstances],
        mesh_prims: &[Vec<(usize, usize)>],
        active_path: &mut [bool],
        scene: &mut CadViewportScene,
    ) {
        let Some(node) = nodes.get(node_idx) else {
            return;
        };
        if active_path[node_idx] {
            return;
        }
        active_path[node_idx] = true;

        let local = if let Some(mat_arr) = node.get("matrix").and_then(JsonValue::as_array) {
            if mat_arr.len() == 16 {
                let mut f = [0.0_f32; 16];
                for (i, v) in mat_arr.iter().enumerate() {
                    f[i] = v.as_f32().unwrap_or(0.0);
                }
                [
                    [f[0], f[1], f[2], f[3]],
                    [f[4], f[5], f[6], f[7]],
                    [f[8], f[9], f[10], f[11]],
                    [f[12], f[13], f[14], f[15]],
                ]
            } else {
                mat4_identity()
            }
        } else {
            let t = node
                .get("translation")
                .and_then(JsonValue::as_f32_array3)
                .unwrap_or([0.0, 0.0, 0.0]);
            let s = node
                .get("scale")
                .and_then(JsonValue::as_f32_array3)
                .unwrap_or([1.0, 1.0, 1.0]);
            let r = node
                .get("rotation")
                .and_then(JsonValue::as_f32_array4)
                .unwrap_or([0.0, 0.0, 0.0, 1.0]);
            mat4_mul(
                mat4_mul(mat4_scale(s[0], s[1], s[2]), mat4_from_quaternion(r)),
                mat4_translation(t[0], t[1], t[2]),
            )
        };
        let world = mat4_mul(local, parent);

        if let Some(m_idx) = node.get("mesh").and_then(JsonValue::as_usize)
            && let Some(prims) = mesh_prims.get(m_idx)
        {
            if let Some(entries) = node_gpu_instances.get(node_idx).and_then(Option::as_ref) {
                for &(inst_local, obj_id) in entries {
                    let inst_world = mat4_mul(inst_local, world);
                    for &(scene_mesh_idx, mat_idx) in prims {
                        let mut inst = CadInstanceData::new(scene_mesh_idx, mat_idx, inst_world);
                        inst.object_id = obj_id;
                        if scene.materials[mat_idx].is_transparent() {
                            inst.flags = inst.flags | CadInstanceFlags::TRANSPARENT_OIT;
                        }
                        scene.instances.push(inst);
                    }
                }
            } else {
                for &(scene_mesh_idx, mat_idx) in prims {
                    let mut inst = CadInstanceData::new(scene_mesh_idx, mat_idx, world);
                    inst.object_id = (node_idx + 1) as u32;
                    if scene.materials[mat_idx].is_transparent() {
                        inst.flags = inst.flags | CadInstanceFlags::TRANSPARENT_OIT;
                    }
                    scene.instances.push(inst);
                }
            }
        }

        if let Some(children) = node.get("children").and_then(JsonValue::as_array) {
            for ch in children {
                if let Some(ci) = ch.as_usize() {
                    traverse_node(
                        ci,
                        world,
                        nodes,
                        node_gpu_instances,
                        mesh_prims,
                        active_path,
                        scene,
                    );
                }
            }
        }

        active_path[node_idx] = false;
    }

    let mut active_path = vec![false; nodes.len()];
    let mut traversed_scene = false;
    if let Some(scenes) = root.get("scenes").and_then(JsonValue::as_array)
        && !scenes.is_empty()
    {
        let active = root
            .get("scene")
            .and_then(JsonValue::as_usize)
            .unwrap_or(0)
            .min(scenes.len() - 1);
        if let Some(root_nodes) = scenes[active].get("nodes").and_then(JsonValue::as_array) {
            for rn in root_nodes {
                if let Some(idx) = rn.as_usize() {
                    traverse_node(
                        idx,
                        mat4_identity(),
                        nodes,
                        &node_gpu_instances,
                        &mesh_prims,
                        &mut active_path,
                        &mut scene,
                    );
                }
            }
            traversed_scene = true;
        }
    }

    if !traversed_scene && !nodes.is_empty() {
        let mut is_child = vec![false; nodes.len()];
        for node in nodes {
            if let Some(children) = node.get("children").and_then(JsonValue::as_array) {
                for ch in children {
                    if let Some(ci) = ch.as_usize()
                        && ci < is_child.len()
                    {
                        is_child[ci] = true;
                    }
                }
            }
        }
        let mut any_root = false;
        for (i, &child) in is_child.iter().enumerate() {
            if !child {
                any_root = true;
                traverse_node(
                    i,
                    mat4_identity(),
                    nodes,
                    &node_gpu_instances,
                    &mesh_prims,
                    &mut active_path,
                    &mut scene,
                );
            }
        }
        if !any_root {
            traverse_node(
                0,
                mat4_identity(),
                nodes,
                &node_gpu_instances,
                &mesh_prims,
                &mut active_path,
                &mut scene,
            );
        }
    }

    if scene.instances.is_empty() {
        for prims in &mesh_prims {
            for &(scene_mesh_idx, mat_idx) in prims {
                let mut inst = CadInstanceData::new(scene_mesh_idx, mat_idx, mat4_identity());
                if scene.materials[mat_idx].is_transparent() {
                    inst.flags = inst.flags | CadInstanceFlags::TRANSPARENT_OIT;
                }
                scene.instances.push(inst);
            }
        }
    }

    Ok(scene)
}

fn convert_topology_to_triangles(raw: &[u32], mode: u32) -> Vec<u32> {
    match mode {
        4 => raw.to_vec(),
        5 if raw.len() >= 3 => {
            let tri_count = raw.len() - 2;
            let mut tris = Vec::with_capacity(tri_count * 3);
            for i in 0..tri_count {
                if (i & 1) == 0 {
                    tris.extend_from_slice(&[raw[i], raw[i + 1], raw[i + 2]]);
                } else {
                    tris.extend_from_slice(&[raw[i + 1], raw[i], raw[i + 2]]);
                }
            }
            tris
        }
        6 if raw.len() >= 3 => {
            let tri_count = raw.len() - 2;
            let mut tris = Vec::with_capacity(tri_count * 3);
            for i in 0..tri_count {
                tris.extend_from_slice(&[raw[0], raw[i + 1], raw[i + 2]]);
            }
            tris
        }
        _ => Vec::new(),
    }
}

fn resolve_uri_bytes(uri: &str, base_dir: Option<&Path>) -> Result<Vec<u8>, GltfLoadError> {
    if let Some(rest) = uri.strip_prefix("data:") {
        let Some((meta, payload)) = rest.split_once(',') else {
            return Err(GltfLoadError::InvalidUri(
                "missing comma in data URI".into(),
            ));
        };
        if !meta.to_ascii_lowercase().contains(";base64") {
            return Ok(percent_decode(payload).into_bytes());
        }
        return decode_base64(payload);
    }

    if let Some(dir) = base_dir {
        let decoded = percent_decode(uri);
        let candidate = dir.join(decoded);
        if candidate.is_file() {
            return Ok(std::fs::read(candidate)?);
        }
    }

    Err(GltfLoadError::InvalidUri(format!(
        "unable to resolve glTF resource URI '{uri}'"
    )))
}

fn percent_decode(input: &str) -> String {
    let bytes = input.as_bytes();
    let mut out = Vec::with_capacity(bytes.len());
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] == b'%'
            && i + 2 < bytes.len()
            && let (Some(hi), Some(lo)) = (hex_nibble(bytes[i + 1]), hex_nibble(bytes[i + 2]))
        {
            out.push((hi << 4) | lo);
            i += 3;
            continue;
        }
        out.push(bytes[i]);
        i += 1;
    }
    String::from_utf8_lossy(&out).into_owned()
}

fn hex_nibble(b: u8) -> Option<u8> {
    match b {
        b'0'..=b'9' => Some(b - b'0'),
        b'a'..=b'f' => Some(b - b'a' + 10),
        b'A'..=b'F' => Some(b - b'A' + 10),
        _ => None,
    }
}

fn decode_base64(input: &str) -> Result<Vec<u8>, GltfLoadError> {
    let mut out = Vec::with_capacity((input.len() * 3) / 4);
    let mut buf = 0u32;
    let mut bits = 0u32;
    for b in input.bytes() {
        if b.is_ascii_whitespace() || b == b'=' {
            continue;
        }
        let val = match b {
            b'A'..=b'Z' => b - b'A',
            b'a'..=b'z' => b - b'a' + 26,
            b'0'..=b'9' => b - b'0' + 52,
            b'+' => 62,
            b'/' => 63,
            _ => return Err(GltfLoadError::InvalidUri("invalid base64 byte".into())),
        };
        buf = (buf << 6) | u32::from(val);
        bits += 6;
        if bits >= 8 {
            bits -= 8;
            out.push((buf >> bits) as u8);
        }
    }
    Ok(out)
}

// -----------------------------------------------------------------------------
// Minimal zero-dependency RFC 8259 JSON parser (100% safe Rust)
// -----------------------------------------------------------------------------

enum JsonValue {
    Null,
    Bool(bool),
    Number(f64),
    String(String),
    Array(Vec<JsonValue>),
    Object(HashMap<String, JsonValue>),
}

impl JsonValue {
    fn get(&self, key: &str) -> Option<&JsonValue> {
        match self {
            JsonValue::Object(map) => map.get(key),
            _ => None,
        }
    }
    fn as_array(&self) -> Option<&Vec<JsonValue>> {
        match self {
            JsonValue::Array(v) => Some(v),
            _ => None,
        }
    }
    fn as_str(&self) -> Option<&str> {
        match self {
            JsonValue::String(s) => Some(s.as_str()),
            _ => None,
        }
    }
    fn as_bool(&self) -> Option<bool> {
        match self {
            JsonValue::Bool(b) => Some(*b),
            _ => None,
        }
    }
    fn as_f32(&self) -> Option<f32> {
        match self {
            JsonValue::Number(n) => Some(*n as f32),
            _ => None,
        }
    }
    fn as_u32(&self) -> Option<u32> {
        match self {
            JsonValue::Number(n) if *n >= 0.0 => Some(*n as u32),
            _ => None,
        }
    }
    fn as_usize(&self) -> Option<usize> {
        match self {
            JsonValue::Number(n) if *n >= 0.0 => Some(*n as usize),
            _ => None,
        }
    }
    fn as_f32_array2(&self) -> Option<[f32; 2]> {
        let a = self.as_array()?;
        if a.len() >= 2 {
            Some([a[0].as_f32()?, a[1].as_f32()?])
        } else {
            None
        }
    }
    fn as_f32_array3(&self) -> Option<[f32; 3]> {
        let a = self.as_array()?;
        if a.len() >= 3 {
            Some([a[0].as_f32()?, a[1].as_f32()?, a[2].as_f32()?])
        } else {
            None
        }
    }
    fn as_f32_array4(&self) -> Option<[f32; 4]> {
        let a = self.as_array()?;
        if a.len() >= 4 {
            Some([
                a[0].as_f32()?,
                a[1].as_f32()?,
                a[2].as_f32()?,
                a[3].as_f32()?,
            ])
        } else {
            None
        }
    }
}

struct JsonParser<'a> {
    bytes: &'a [u8],
    pos: usize,
}

impl<'a> JsonParser<'a> {
    fn new(src: &'a str) -> Self {
        Self {
            bytes: src.as_bytes(),
            pos: 0,
        }
    }

    fn skip_ws(&mut self) {
        while self.pos < self.bytes.len()
            && matches!(self.bytes[self.pos], b' ' | b'\t' | b'\r' | b'\n')
        {
            self.pos += 1;
        }
    }

    fn peek(&mut self) -> Option<u8> {
        self.skip_ws();
        self.bytes.get(self.pos).copied()
    }

    fn parse_value(&mut self) -> Result<JsonValue, GltfLoadError> {
        match self.peek() {
            Some(b'{') => self.parse_object(),
            Some(b'[') => self.parse_array(),
            Some(b'"') => self.parse_string().map(JsonValue::String),
            Some(b't') => {
                self.expect_literal(b"true")?;
                Ok(JsonValue::Bool(true))
            }
            Some(b'f') => {
                self.expect_literal(b"false")?;
                Ok(JsonValue::Bool(false))
            }
            Some(b'n') => {
                self.expect_literal(b"null")?;
                Ok(JsonValue::Null)
            }
            Some(b'-' | b'0'..=b'9') => self.parse_number(),
            _ => Err(GltfLoadError::InvalidJson(format!(
                "unexpected token at byte {}",
                self.pos
            ))),
        }
    }

    fn expect_literal(&mut self, lit: &[u8]) -> Result<(), GltfLoadError> {
        self.skip_ws();
        if self.bytes.get(self.pos..self.pos + lit.len()) == Some(lit) {
            self.pos += lit.len();
            Ok(())
        } else {
            Err(GltfLoadError::InvalidJson("unexpected literal".into()))
        }
    }

    fn parse_object(&mut self) -> Result<JsonValue, GltfLoadError> {
        self.pos += 1; // '{'
        let mut map = HashMap::new();
        if self.peek() == Some(b'}') {
            self.pos += 1;
            return Ok(JsonValue::Object(map));
        }
        loop {
            let key = self.parse_string()?;
            if self.peek() != Some(b':') {
                return Err(GltfLoadError::InvalidJson("expected ':' in object".into()));
            }
            self.pos += 1;
            let val = self.parse_value()?;
            map.insert(key, val);
            match self.peek() {
                Some(b',') => self.pos += 1,
                Some(b'}') => {
                    self.pos += 1;
                    break;
                }
                _ => return Err(GltfLoadError::InvalidJson("expected ',' or '}'".into())),
            }
        }
        Ok(JsonValue::Object(map))
    }

    fn parse_array(&mut self) -> Result<JsonValue, GltfLoadError> {
        self.pos += 1; // '['
        let mut items = Vec::new();
        if self.peek() == Some(b']') {
            self.pos += 1;
            return Ok(JsonValue::Array(items));
        }
        loop {
            items.push(self.parse_value()?);
            match self.peek() {
                Some(b',') => self.pos += 1,
                Some(b']') => {
                    self.pos += 1;
                    break;
                }
                _ => return Err(GltfLoadError::InvalidJson("expected ',' or ']'".into())),
            }
        }
        Ok(JsonValue::Array(items))
    }

    fn parse_string(&mut self) -> Result<String, GltfLoadError> {
        self.skip_ws();
        if self.bytes.get(self.pos) != Some(&b'"') {
            return Err(GltfLoadError::InvalidJson("expected string quote".into()));
        }
        self.pos += 1;
        let mut out = String::new();
        while self.pos < self.bytes.len() {
            let b = self.bytes[self.pos];
            self.pos += 1;
            if b == b'"' {
                return Ok(out);
            }
            if b == b'\\' && self.pos < self.bytes.len() {
                let esc = self.bytes[self.pos];
                self.pos += 1;
                match esc {
                    b'"' => out.push('"'),
                    b'\\' => out.push('\\'),
                    b'/' => out.push('/'),
                    b'b' => out.push('\u{0008}'),
                    b'f' => out.push('\u{000C}'),
                    b'n' => out.push('\n'),
                    b'r' => out.push('\r'),
                    b't' => out.push('\t'),
                    b'u' if self.pos + 4 <= self.bytes.len() => {
                        let hex = std::str::from_utf8(&self.bytes[self.pos..self.pos + 4])
                            .unwrap_or("0000");
                        self.pos += 4;
                        if let Ok(cp) = u32::from_str_radix(hex, 16)
                            && let Some(ch) = char::from_u32(cp)
                        {
                            out.push(ch);
                        }
                    }
                    other => out.push(other as char),
                }
            } else {
                out.push(b as char);
            }
        }
        Err(GltfLoadError::InvalidJson("unterminated string".into()))
    }

    fn parse_number(&mut self) -> Result<JsonValue, GltfLoadError> {
        self.skip_ws();
        let start = self.pos;
        while self.pos < self.bytes.len()
            && matches!(
                self.bytes[self.pos],
                b'-' | b'+' | b'0'..=b'9' | b'.' | b'e' | b'E'
            )
        {
            self.pos += 1;
        }
        let s = std::str::from_utf8(&self.bytes[start..self.pos])
            .map_err(|e| GltfLoadError::InvalidJson(e.to_string()))?;
        let n = s
            .parse::<f64>()
            .map_err(|e| GltfLoadError::InvalidJson(e.to_string()))?;
        Ok(JsonValue::Number(n))
    }
}
