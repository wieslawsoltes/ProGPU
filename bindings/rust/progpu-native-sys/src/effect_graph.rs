// Raw FFI bindings for `progpu_native_effect_graph.h` (Pillar 3: Unified WGSL Effect Graph & Material System).

use crate::progpu::{progpu_native_engine, progpu_native_status};

#[repr(C)]
pub struct progpu_native_effect_graph {
    _unused: [u8; 0],
}

pub const PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASSES: u32 = 64;
pub const PROGPU_NATIVE_EFFECT_GRAPH_MAX_EXTRA_INPUTS: u32 = 8;
pub const PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASS_INPUTS: usize = 9;
pub const PROGPU_NATIVE_EFFECT_GRAPH_MAX_SLOTS: u32 = 32;
pub const PROGPU_NATIVE_EFFECT_GRAPH_MAX_UNIFORM_BYTES: u32 = 65536;
pub const PROGPU_NATIVE_EFFECT_GRAPH_MAX_DOWNSAMPLE_SHIFT: u32 = 6;
pub const PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL: u32 = 0xffff_ffff;

pub const PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_CLAMP: u32 = 0;
pub const PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_REPEAT: u32 = 1;
pub const PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_MIRROR: u32 = 2;
pub const PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_NEAREST_CLAMP: u32 = 3;
pub const PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_NEAREST_REPEAT: u32 = 4;

pub const PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA8_UNORM: u32 = 0;
pub const PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_BGRA8_UNORM: u32 = 1;
pub const PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA16_FLOAT: u32 = 2;

pub const PROGPU_NATIVE_EFFECT_GRAPH_INPUT_NONE: u32 = 0;
pub const PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CONTENT: u32 = 1;
pub const PROGPU_NATIVE_EFFECT_GRAPH_INPUT_BACKDROP: u32 = 2;
pub const PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CHILD_IMAGE: u32 = 3;
pub const PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT: u32 = 4;
pub const PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_LUMA: u32 = 5;
pub const PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_CHROMA: u32 = 6;

pub const PROGPU_NATIVE_EFFECT_GRAPH_TRANSITION_DISSOLVE: u32 = 0;
pub const PROGPU_NATIVE_EFFECT_GRAPH_TRANSITION_MASK: u32 = 1;
pub const PROGPU_NATIVE_EFFECT_GRAPH_TRANSITION_WIPE: u32 = 2;
pub const PROGPU_NATIVE_EFFECT_GRAPH_TRANSITION_BLUR_CROSSFADE: u32 = 3;

pub const PROGPU_NATIVE_EFFECT_GRAPH_GLASS_ROUNDED_RECT: u32 = 0;
pub const PROGPU_NATIVE_EFFECT_GRAPH_GLASS_CAPSULE: u32 = 1;
pub const PROGPU_NATIVE_EFFECT_GRAPH_GLASS_MERGED_SDF: u32 = 2;

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_effect_graph_input_binding {
    pub source_kind: u32,
    pub slot_index: u32,
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_effect_graph_pass_desc {
    pub struct_size: u32,
    pub uniform_size: u32,
    pub wgsl: *const ::core::ffi::c_char,
    pub wgsl_size: usize,
    pub vertex_entry: *const ::core::ffi::c_char,
    pub fragment_entry: *const ::core::ffi::c_char,
    pub initial_uniforms: *const ::core::ffi::c_void,
    pub sampler_mode: u32,
    pub input_count: u32,
    pub inputs:
        [progpu_native_effect_graph_input_binding; PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASS_INPUTS],
    pub output_slot: u32,
    pub downsample_shift: u32,
    pub target_format: u32,
    pub reserved: u32,
}

impl Default for progpu_native_effect_graph_pass_desc {
    fn default() -> Self {
        Self {
            struct_size: core::mem::size_of::<Self>() as u32,
            uniform_size: 0,
            wgsl: core::ptr::null(),
            wgsl_size: 0,
            vertex_entry: core::ptr::null(),
            fragment_entry: core::ptr::null(),
            initial_uniforms: core::ptr::null(),
            sampler_mode: 0,
            input_count: 0,
            inputs: [progpu_native_effect_graph_input_binding::default();
                PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASS_INPUTS],
            output_slot: PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL,
            downsample_shift: 0,
            target_format: PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA8_UNORM,
            reserved: 0,
        }
    }
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_effect_graph_desc {
    pub struct_size: u32,
    pub pass_count: u32,
    pub intermediate_slot_count: u32,
    pub reserved: u32,
    pub structural_hash: u64,
    pub passes: *const progpu_native_effect_graph_pass_desc,
}

impl Default for progpu_native_effect_graph_desc {
    fn default() -> Self {
        Self {
            struct_size: core::mem::size_of::<Self>() as u32,
            pass_count: 0,
            intermediate_slot_count: 0,
            reserved: 0,
            structural_hash: 0,
            passes: core::ptr::null(),
        }
    }
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_effect_graph_execute_params {
    pub struct_size: u32,
    pub width: u32,
    pub height: u32,
    pub child_view_count: u32,
    pub content_view: usize,
    pub backdrop_view: usize,
    pub output_view: usize,
    pub child_views: *const usize,
    pub planar_luma_view: usize,
    pub planar_chroma_view: usize,
}

impl Default for progpu_native_effect_graph_execute_params {
    fn default() -> Self {
        Self {
            struct_size: core::mem::size_of::<Self>() as u32,
            width: 0,
            height: 0,
            child_view_count: 0,
            content_view: 0,
            backdrop_view: 0,
            output_view: 0,
            child_views: core::ptr::null(),
            planar_luma_view: 0,
            planar_chroma_view: 0,
        }
    }
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_effect_graph_acrylic_desc {
    pub struct_size: u32,
    pub blur_iterations: u32,
    pub use_fallback: u32,
    pub target_format: u32,
    pub tint_color: [f32; 4],
    pub luminosity_color: [f32; 4],
    pub fallback_color: [f32; 4],
    pub noise_color: [f32; 4],
    pub corner_radii: [f32; 4],
    pub blur_radius: f32,
    pub tint_opacity: f32,
    pub luminosity_opacity: f32,
    pub material_opacity: f32,
    pub noise_opacity: f32,
    pub saturation: f32,
    pub noise_origin_x: f32,
    pub noise_origin_y: f32,
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_effect_graph_mica_desc {
    pub struct_size: u32,
    pub blur_iterations: u32,
    pub is_alt: u32,
    pub use_fallback: u32,
    pub target_format: u32,
    pub reserved: u32,
    pub tint_color: [f32; 4],
    pub luminosity_color: [f32; 4],
    pub fallback_color: [f32; 4],
    pub blur_radius: f32,
    pub tint_opacity: f32,
    pub luminosity_opacity: f32,
    pub saturation: f32,
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_effect_graph_liquid_glass_desc {
    pub struct_size: u32,
    pub blur_iterations: u32,
    pub shape_kind: u32,
    pub secondary_rect_count: u32,
    pub reduce_transparency: u32,
    pub increase_contrast: u32,
    pub dark_mode: u32,
    pub target_format: u32,
    pub tint_color: [f32; 4],
    pub fallback_color: [f32; 4],
    pub corner_radii: [f32; 4],
    pub secondary_rects: [[f32; 4]; 3],
    pub blur_radius: f32,
    pub refraction_strength: f32,
    pub chromatic_dispersion: f32,
    pub fresnel_intensity: f32,
    pub specular_intensity: f32,
    pub specular_angle_rad: f32,
    pub vibrancy: f32,
    pub merge_smoothness: f32,
    pub secondary_corner_radius: f32,
    pub opacity: f32,
    pub rim_thickness: f32,
    pub ior: f32,
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_effect_graph_transition_desc {
    pub struct_size: u32,
    pub kind: u32,
    pub stochastic_dissolve: u32,
    pub target_format: u32,
    pub progress: f32,
    pub smoothness: f32,
    pub angle_rad: f32,
    pub blur_strength: f32,
}

unsafe extern "C" {
    pub fn progpu_native_effect_graph_validate_desc(
        desc: *const progpu_native_effect_graph_desc,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_compute_kawase_slot_count(
        blur_iterations: u32,
        has_post_material_pass: u32,
    ) -> u32;
    pub fn progpu_native_effect_graph_pack_acrylic_uniforms(
        desc: *const progpu_native_effect_graph_acrylic_desc,
        viewport_width: u32,
        viewport_height: u32,
        out_uniforms: *mut f32,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_pack_mica_uniforms(
        desc: *const progpu_native_effect_graph_mica_desc,
        viewport_width: u32,
        viewport_height: u32,
        out_uniforms: *mut f32,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_pack_liquid_glass_uniforms(
        desc: *const progpu_native_effect_graph_liquid_glass_desc,
        viewport_width: u32,
        viewport_height: u32,
        out_uniforms: *mut f32,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_pack_transition_uniforms(
        desc: *const progpu_native_effect_graph_transition_desc,
        viewport_width: u32,
        viewport_height: u32,
        out_uniforms: *mut f32,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_create(
        engine: *mut progpu_native_engine,
        desc: *const progpu_native_effect_graph_desc,
        out_graph: *mut *mut progpu_native_effect_graph,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_destroy(graph: *mut progpu_native_effect_graph);
    pub fn progpu_native_effect_graph_update_pass_uniforms(
        graph: *mut progpu_native_effect_graph,
        pass_index: u32,
        uniform_data: *const ::core::ffi::c_void,
        uniform_size: usize,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_execute(
        graph: *mut progpu_native_effect_graph,
        params: *const progpu_native_effect_graph_execute_params,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_get_pass_count(
        graph: *const progpu_native_effect_graph,
    ) -> u32;
    pub fn progpu_native_effect_graph_get_structural_hash(
        graph: *const progpu_native_effect_graph,
    ) -> u64;
    pub fn progpu_native_effect_graph_create_acrylic(
        engine: *mut progpu_native_engine,
        desc: *const progpu_native_effect_graph_acrylic_desc,
        out_graph: *mut *mut progpu_native_effect_graph,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_create_mica(
        engine: *mut progpu_native_engine,
        desc: *const progpu_native_effect_graph_mica_desc,
        out_graph: *mut *mut progpu_native_effect_graph,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_create_liquid_glass(
        engine: *mut progpu_native_engine,
        desc: *const progpu_native_effect_graph_liquid_glass_desc,
        out_graph: *mut *mut progpu_native_effect_graph,
    ) -> progpu_native_status;
    pub fn progpu_native_effect_graph_create_transition(
        engine: *mut progpu_native_engine,
        desc: *const progpu_native_effect_graph_transition_desc,
        out_graph: *mut *mut progpu_native_effect_graph,
    ) -> progpu_native_status;
}
