//! Safe Rust wrapper over `progpu_native_spatial_index.h` (persistent GPU/CPU LBVH + CSR tiled spatial grid + TLAS).

use progpu_native_sys::progpu::{
    PROGPU_NATIVE_STATUS_SUCCESS, progpu_native_affine_2d, progpu_native_engine,
    progpu_native_status,
};
use progpu_native_sys::spatial_index::{
    self, PROGPU_NATIVE_SPATIAL_BUILD_DISABLE_TILED_GRID,
    PROGPU_NATIVE_SPATIAL_BUILD_ENABLE_TILED_GRID, PROGPU_NATIVE_SPATIAL_BUILD_FULL,
    PROGPU_NATIVE_SPATIAL_BUILD_REFIT_ONLY, PROGPU_NATIVE_SPATIAL_MARQUEE_CROSSING,
    PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE, PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_RECT,
    PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW, progpu_native_spatial_entity,
    progpu_native_spatial_entity_span, progpu_native_spatial_group_tlas_desc,
    progpu_native_spatial_hit_result, progpu_native_spatial_index,
    progpu_native_spatial_index_create_desc, progpu_native_spatial_index_stats,
    progpu_native_spatial_marquee_query_desc, progpu_native_spatial_point_query_desc,
    progpu_native_spatial_radius_query_desc, progpu_native_spatial_segment,
};

/// Marquee containment mode.
#[derive(Debug, Copy, Clone, Eq, PartialEq)]
pub enum SpatialMarqueeMode {
    /// Entity must lie completely inside the marquee region.
    Window,
    /// Entity intersects, touches, or lies inside the marquee region.
    Crossing,
}

/// Marquee query geometry shape.
#[derive(Debug, Copy, Clone, Eq, PartialEq)]
pub enum SpatialMarqueeShape {
    /// Axis-aligned rectangle in query coordinates.
    Rect,
    /// Axis-aligned ellipse inscribed in the bounding rectangle.
    Ellipse,
}

/// Owned, thread-safe persistent spatial index handle backed by `progpu_native_spatial_index`.
pub struct NativeSpatialIndex {
    raw: *mut progpu_native_spatial_index,
}

// SAFETY: `progpu_native_spatial_index` synchronizes concurrent queries via `std::shared_mutex`.
unsafe impl Send for NativeSpatialIndex {}
// SAFETY: Read queries share a `std::shared_lock`, mutations require `&mut self`.
unsafe impl Sync for NativeSpatialIndex {}

impl Drop for NativeSpatialIndex {
    fn drop(&mut self) {
        if !self.raw.is_null() {
            // SAFETY: `self.raw` was created by `progpu_native_spatial_index_create`.
            unsafe { spatial_index::progpu_native_spatial_index_destroy(self.raw) };
            self.raw = core::ptr::null_mut();
        }
    }
}

impl NativeSpatialIndex {
    /// Creates a deterministic CPU/GPU-mirror persistent spatial index (no engine required).
    pub fn new(
        max_grid_dimension: u32,
        max_cells_per_entity: u32,
    ) -> Result<Self, progpu_native_status> {
        // SAFETY: Passing null engine selects deterministic CPU reference mode.
        unsafe {
            Self::new_with_engine(
                core::ptr::null_mut(),
                max_grid_dimension,
                max_cells_per_entity,
            )
        }
    }

    /// Creates a persistent spatial index optionally bound to a live `progpu_native_engine`.
    ///
    /// # Safety
    /// If `engine` is non-null, it must outlive the returned `NativeSpatialIndex`.
    pub unsafe fn new_with_engine(
        engine: *mut progpu_native_engine,
        max_grid_dimension: u32,
        max_cells_per_entity: u32,
    ) -> Result<Self, progpu_native_status> {
        let desc = progpu_native_spatial_index_create_desc {
            struct_size: core::mem::size_of::<progpu_native_spatial_index_create_desc>() as u32,
            flags: 0,
            engine,
            max_grid_dimension,
            max_cells_per_entity,
        };
        let mut raw = core::ptr::null_mut();
        // SAFETY: `desc` and `raw` are valid pointers for the duration of the call.
        let status = unsafe { spatial_index::progpu_native_spatial_index_create(&desc, &mut raw) };
        if status == PROGPU_NATIVE_STATUS_SUCCESS && !raw.is_null() {
            Ok(Self { raw })
        } else {
            Err(status)
        }
    }

    /// Uploads compact entity AABBs plus optional span/segment arrays without duplicating full scene geometry.
    pub fn upload_entities(
        &mut self,
        entities: &[progpu_native_spatial_entity],
        spans: &[progpu_native_spatial_entity_span],
        segments: &[progpu_native_spatial_segment],
    ) -> Result<(), progpu_native_status> {
        let status = unsafe {
            spatial_index::progpu_native_spatial_index_upload_entities(
                self.raw,
                if entities.is_empty() {
                    core::ptr::null()
                } else {
                    entities.as_ptr()
                },
                entities.len() as u32,
                if spans.is_empty() {
                    core::ptr::null()
                } else {
                    spans.as_ptr()
                },
                spans.len() as u32,
                if segments.is_empty() {
                    core::ptr::null()
                } else {
                    segments.as_ptr()
                },
                segments.len() as u32,
            )
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok(())
        } else {
            Err(status)
        }
    }

    /// Upserts a retained group TLAS instance (O(G) transform refit without rebuilding entity BLAS).
    pub fn upsert_group_tlas(
        &mut self,
        mut desc: progpu_native_spatial_group_tlas_desc,
    ) -> Result<(), progpu_native_status> {
        desc.struct_size = core::mem::size_of::<progpu_native_spatial_group_tlas_desc>() as u32;
        let status = unsafe {
            spatial_index::progpu_native_spatial_index_upsert_group_tlas(self.raw, &desc)
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok(())
        } else {
            Err(status)
        }
    }

    /// Removes a retained group TLAS instance by `group_id`.
    pub fn remove_group_tlas(&mut self, group_id: u32) -> Result<(), progpu_native_status> {
        let status = unsafe {
            spatial_index::progpu_native_spatial_index_remove_group_tlas(self.raw, group_id)
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok(())
        } else {
            Err(status)
        }
    }

    /// Removes all retained group TLAS instances so shrunk group lists leave no ghost groups.
    pub fn clear_groups(&mut self) -> Result<(), progpu_native_status> {
        let status = unsafe { spatial_index::progpu_native_spatial_index_clear_groups(self.raw) };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok(())
        } else {
            Err(status)
        }
    }

    /// Builds or refits the persistent LBVH and optional dynamic CSR tiled grid.
    pub fn build_or_refit(
        &mut self,
        refit_only: bool,
        enable_tiled_grid: bool,
    ) -> Result<(), progpu_native_status> {
        let mut flags = PROGPU_NATIVE_SPATIAL_BUILD_FULL;
        if refit_only {
            flags |= PROGPU_NATIVE_SPATIAL_BUILD_REFIT_ONLY;
        }
        if enable_tiled_grid {
            flags |= PROGPU_NATIVE_SPATIAL_BUILD_ENABLE_TILED_GRID;
        } else {
            flags |= PROGPU_NATIVE_SPATIAL_BUILD_DISABLE_TILED_GRID;
        }
        let status =
            unsafe { spatial_index::progpu_native_spatial_index_build_or_refit(self.raw, flags) };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok(())
        } else {
            Err(status)
        }
    }

    /// Queries ordered point hits (highest `z_order` first), returning `(hits, total_matches)`.
    pub fn query_point(
        &self,
        x: f32,
        y: f32,
        pick_tolerance: f32,
        filter_mask: u32,
        inv_camera: Option<progpu_native_affine_2d>,
        max_results: usize,
    ) -> Result<(Vec<progpu_native_spatial_hit_result>, u32), progpu_native_status> {
        let query = progpu_native_spatial_point_query_desc {
            struct_size: core::mem::size_of::<progpu_native_spatial_point_query_desc>() as u32,
            x,
            y,
            pick_tolerance,
            filter_mask,
            use_inv_camera: u32::from(inv_camera.is_some()),
            inv_camera: inv_camera.unwrap_or(progpu_native_affine_2d {
                m11: 1.0,
                m12: 0.0,
                m21: 0.0,
                m22: 1.0,
                m31: 0.0,
                m32: 0.0,
            }),
        };
        let mut results = vec![progpu_native_spatial_hit_result::default(); max_results];
        let mut written = 0u32;
        let mut total = 0u32;
        let status = unsafe {
            spatial_index::progpu_native_spatial_index_query_point(
                self.raw,
                &query,
                if results.is_empty() {
                    core::ptr::null_mut()
                } else {
                    results.as_mut_ptr()
                },
                results.len() as u32,
                &mut written,
                &mut total,
            )
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            results.truncate(written as usize);
            Ok((results, total))
        } else {
            Err(status)
        }
    }

    /// Executes a batch of hover point queries in one call.
    pub fn query_hover_batch(
        &self,
        queries: &[progpu_native_spatial_point_query_desc],
    ) -> Result<Vec<progpu_native_spatial_hit_result>, progpu_native_status> {
        if queries.is_empty() {
            return Ok(Vec::new());
        }
        let mut out = vec![progpu_native_spatial_hit_result::default(); queries.len()];
        let status = unsafe {
            spatial_index::progpu_native_spatial_index_query_hover_batch(
                self.raw,
                queries.as_ptr(),
                queries.len() as u32,
                out.as_mut_ptr(),
            )
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok(out)
        } else {
            Err(status)
        }
    }

    /// Queries marquee-selected entities (Window or Crossing, Rect or Ellipse) with dynamic capacity.
    #[allow(clippy::too_many_arguments)]
    pub fn query_marquee(
        &self,
        min_x: f32,
        min_y: f32,
        max_x: f32,
        max_y: f32,
        mode: SpatialMarqueeMode,
        shape: SpatialMarqueeShape,
        filter_mask: u32,
        inv_camera: Option<progpu_native_affine_2d>,
        max_results: usize,
    ) -> Result<(Vec<progpu_native_spatial_hit_result>, u32), progpu_native_status> {
        let query = progpu_native_spatial_marquee_query_desc {
            struct_size: core::mem::size_of::<progpu_native_spatial_marquee_query_desc>() as u32,
            min_x,
            min_y,
            max_x,
            max_y,
            mode: match mode {
                SpatialMarqueeMode::Window => PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW,
                SpatialMarqueeMode::Crossing => PROGPU_NATIVE_SPATIAL_MARQUEE_CROSSING,
            },
            shape: match shape {
                SpatialMarqueeShape::Rect => PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_RECT,
                SpatialMarqueeShape::Ellipse => PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE,
            },
            filter_mask,
            use_inv_camera: u32::from(inv_camera.is_some()),
            inv_camera: inv_camera.unwrap_or(progpu_native_affine_2d {
                m11: 1.0,
                m12: 0.0,
                m21: 0.0,
                m22: 1.0,
                m31: 0.0,
                m32: 0.0,
            }),
        };
        let mut results = vec![progpu_native_spatial_hit_result::default(); max_results];
        let mut written = 0u32;
        let mut total = 0u32;
        let status = unsafe {
            spatial_index::progpu_native_spatial_index_query_marquee(
                self.raw,
                &query,
                if results.is_empty() {
                    core::ptr::null_mut()
                } else {
                    results.as_mut_ptr()
                },
                results.len() as u32,
                &mut written,
                &mut total,
            )
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            results.truncate(written as usize);
            Ok((results, total))
        } else {
            Err(status)
        }
    }

    /// Queries the nearest entity within `radius` (for CAD snap and node-graph port/wire snapping).
    pub fn query_radius(
        &self,
        x: f32,
        y: f32,
        radius: f32,
        filter_mask: u32,
        inv_camera: Option<progpu_native_affine_2d>,
    ) -> Result<Option<progpu_native_spatial_hit_result>, progpu_native_status> {
        let query = progpu_native_spatial_radius_query_desc {
            struct_size: core::mem::size_of::<progpu_native_spatial_radius_query_desc>() as u32,
            x,
            y,
            radius,
            filter_mask,
            use_inv_camera: u32::from(inv_camera.is_some()),
            inv_camera: inv_camera.unwrap_or(progpu_native_affine_2d {
                m11: 1.0,
                m12: 0.0,
                m21: 0.0,
                m22: 1.0,
                m31: 0.0,
                m32: 0.0,
            }),
        };
        let mut hit = progpu_native_spatial_hit_result::default();
        let status = unsafe {
            spatial_index::progpu_native_spatial_index_query_radius(self.raw, &query, &mut hit)
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok((hit.hit != 0).then_some(hit))
        } else {
            Err(status)
        }
    }

    /// Returns index statistics (entity/node/grid/group counts and BLAS/TLAS generations).
    pub fn stats(&self) -> Result<progpu_native_spatial_index_stats, progpu_native_status> {
        let mut stats = progpu_native_spatial_index_stats {
            struct_size: core::mem::size_of::<progpu_native_spatial_index_stats>() as u32,
            ..Default::default()
        };
        let status =
            unsafe { spatial_index::progpu_native_spatial_index_get_stats(self.raw, &mut stats) };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            Ok(stats)
        } else {
            Err(status)
        }
    }
}
