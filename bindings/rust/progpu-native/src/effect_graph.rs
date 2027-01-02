//! Safe Rust wrapper over `progpu_native_effect_graph.h` (Unified WGSL Effect Graph & Material System).

use progpu_native_sys::effect_graph::{
    self, progpu_native_effect_graph, progpu_native_effect_graph_acrylic_desc,
    progpu_native_effect_graph_desc, progpu_native_effect_graph_execute_params,
    progpu_native_effect_graph_liquid_glass_desc, progpu_native_effect_graph_mica_desc,
    progpu_native_effect_graph_transition_desc, PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_CHROMA,
    PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_LUMA,
};
use progpu_native_sys::progpu::{
    progpu_native_engine, progpu_native_status, PROGPU_NATIVE_STATUS_SUCCESS,
};

/// Owned compiled multi-pass WGSL effect graph handle (single-command-encoder execution).
pub struct NativeEffectGraph {
    raw: *mut progpu_native_effect_graph,
}

impl Drop for NativeEffectGraph {
    fn drop(&mut self) {
        if !self.raw.is_null() {
            // SAFETY: `self.raw` was created by a `progpu_native_effect_graph_create*` constructor.
            unsafe { effect_graph::progpu_native_effect_graph_destroy(self.raw) };
            self.raw = core::ptr::null_mut();
        }
    }
}

impl NativeEffectGraph {
    /// Input binding source kind for the planar Y (luma) video plane (`NV12` / `P010`).
    pub const INPUT_PLANAR_LUMA: u32 = PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_LUMA;
    /// Input binding source kind for the interleaved planar UV (chroma) video plane (`NV12` / `P010`).
    pub const INPUT_PLANAR_CHROMA: u32 = PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_CHROMA;

    /// Validates a compiled WGSL effect graph descriptor on CPU without needing a GPU device.
    pub fn validate_desc(
        desc: &progpu_native_effect_graph_desc,
    ) -> Result<(), progpu_native_status> {
        let status = unsafe { effect_graph::progpu_native_effect_graph_validate_desc(desc) };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok(())
        } else {
            Err(status)
        }
    }

    /// Creates a custom multi-pass WGSL effect graph on `engine`.
    ///
    /// # Safety
    /// `engine` must be a live owner-thread `progpu_native_engine` outliving the returned graph.
    pub unsafe fn create(
        engine: *mut progpu_native_engine,
        desc: &progpu_native_effect_graph_desc,
    ) -> Result<Self, progpu_native_status> {
        let mut raw = core::ptr::null_mut();
        let status =
            unsafe { effect_graph::progpu_native_effect_graph_create(engine, desc, &mut raw) };
        if status == PROGPU_NATIVE_STATUS_SUCCESS && !raw.is_null() {
            Ok(Self { raw })
        } else {
            Err(status)
        }
    }

    /// Creates the built-in WinUI Acrylic compiled WGSL effect graph.
    ///
    /// # Safety
    /// `engine` must be a live owner-thread `progpu_native_engine` outliving the returned graph.
    pub unsafe fn create_acrylic(
        engine: *mut progpu_native_engine,
        mut desc: progpu_native_effect_graph_acrylic_desc,
    ) -> Result<Self, progpu_native_status> {
        desc.struct_size = core::mem::size_of::<progpu_native_effect_graph_acrylic_desc>() as u32;
        let mut raw = core::ptr::null_mut();
        let status = unsafe {
            effect_graph::progpu_native_effect_graph_create_acrylic(engine, &desc, &mut raw)
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS && !raw.is_null() {
            Ok(Self { raw })
        } else {
            Err(status)
        }
    }

    /// Creates the built-in WinUI Mica / MicaAlt compiled WGSL effect graph.
    ///
    /// # Safety
    /// `engine` must be a live owner-thread `progpu_native_engine` outliving the returned graph.
    pub unsafe fn create_mica(
        engine: *mut progpu_native_engine,
        mut desc: progpu_native_effect_graph_mica_desc,
    ) -> Result<Self, progpu_native_status> {
        desc.struct_size = core::mem::size_of::<progpu_native_effect_graph_mica_desc>() as u32;
        let mut raw = core::ptr::null_mut();
        let status = unsafe {
            effect_graph::progpu_native_effect_graph_create_mica(engine, &desc, &mut raw)
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS && !raw.is_null() {
            Ok(Self { raw })
        } else {
            Err(status)
        }
    }

    /// Creates the built-in macOS 26 Liquid Glass compiled WGSL effect graph.
    ///
    /// # Safety
    /// `engine` must be a live owner-thread `progpu_native_engine` outliving the returned graph.
    pub unsafe fn create_liquid_glass(
        engine: *mut progpu_native_engine,
        mut desc: progpu_native_effect_graph_liquid_glass_desc,
    ) -> Result<Self, progpu_native_status> {
        desc.struct_size =
            core::mem::size_of::<progpu_native_effect_graph_liquid_glass_desc>() as u32;
        let mut raw = core::ptr::null_mut();
        let status = unsafe {
            effect_graph::progpu_native_effect_graph_create_liquid_glass(engine, &desc, &mut raw)
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS && !raw.is_null() {
            Ok(Self { raw })
        } else {
            Err(status)
        }
    }

    /// Creates a built-in animated shader transition effect graph.
    ///
    /// # Safety
    /// `engine` must be a live owner-thread `progpu_native_engine` outliving the returned graph.
    pub unsafe fn create_transition(
        engine: *mut progpu_native_engine,
        mut desc: progpu_native_effect_graph_transition_desc,
    ) -> Result<Self, progpu_native_status> {
        desc.struct_size =
            core::mem::size_of::<progpu_native_effect_graph_transition_desc>() as u32;
        let mut raw = core::ptr::null_mut();
        let status = unsafe {
            effect_graph::progpu_native_effect_graph_create_transition(engine, &desc, &mut raw)
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS && !raw.is_null() {
            Ok(Self { raw })
        } else {
            Err(status)
        }
    }

    /// Dynamically updates a pass's uniform buffer without rebuilding pipelines.
    pub fn update_pass_uniforms(
        &mut self,
        pass_index: u32,
        uniform_bytes: &[u8],
    ) -> Result<(), progpu_native_status> {
        let status = unsafe {
            effect_graph::progpu_native_effect_graph_update_pass_uniforms(
                self.raw,
                pass_index,
                uniform_bytes.as_ptr().cast(),
                uniform_bytes.len(),
            )
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok(())
        } else {
            Err(status)
        }
    }

    /// Executes all compiled passes in a single `WGPUCommandEncoder` submission.
    ///
    /// # Safety
    /// All texture view handles in `params` must be valid same-device `WGPUTextureView` handles.
    pub unsafe fn execute(
        &mut self,
        mut params: progpu_native_effect_graph_execute_params,
    ) -> Result<(), progpu_native_status> {
        params.struct_size =
            core::mem::size_of::<progpu_native_effect_graph_execute_params>() as u32;
        let status = unsafe { effect_graph::progpu_native_effect_graph_execute(self.raw, &params) };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok(())
        } else {
            Err(status)
        }
    }

    /// Executes all compiled passes with explicit planar luma/chroma views in a single
    /// `WGPUCommandEncoder` submission.
    ///
    /// # Safety
    /// All texture view handles must be valid same-device `WGPUTextureView` handles.
    pub unsafe fn execute_planar(
        &mut self,
        width: u32,
        height: u32,
        planar_luma_view: usize,
        planar_chroma_view: usize,
        output_view: usize,
    ) -> Result<(), progpu_native_status> {
        let params = progpu_native_effect_graph_execute_params {
            struct_size: core::mem::size_of::<progpu_native_effect_graph_execute_params>() as u32,
            width,
            height,
            child_view_count: 0,
            content_view: planar_luma_view,
            backdrop_view: 0,
            output_view,
            child_views: core::ptr::null(),
            planar_luma_view,
            planar_chroma_view,
        };
        unsafe { self.execute(params) }
    }

    /// Number of compiled render passes in this effect graph.
    pub fn pass_count(&self) -> u32 {
        unsafe { effect_graph::progpu_native_effect_graph_get_pass_count(self.raw) }
    }

    /// Structural pipeline cache hash independent of animated uniform values.
    pub fn structural_hash(&self) -> u64 {
        unsafe { effect_graph::progpu_native_effect_graph_get_structural_hash(self.raw) }
    }
}
