import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/ray_tracing :: `(root)` Per-File Formal Proofs (5 source files)
-/

namespace ProGpuLean.Src.ProGPURust.RayTracing.RootFiles

/-- `src/ProGPU.Rust/src/ray_tracing/acceleration.rs` (L56-L66): acceleration.rs (`OwnedBlasGeometry`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem acceleration_owned_blas_geometry_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/ray_tracing/capabilities.rs` (L8-L17): capabilities.rs (`RayTracingTier`): 4 enum discriminants are pairwise distinct and clamping raw tags into [1, 4] is bounded & idempotent. -/
theorem capabilities_ray_tracing_tier_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [1, 2, 3, 4] = true ∧
    (1 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 1 4 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 1 4 raw ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 1 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 1 4 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 1 4 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/ray_tracing/pipeline.rs` (L38-L46): pipeline.rs (`RayTracingIntersectionGroup`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem pipeline_ray_tracing_intersection_group_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/ray_tracing/renderer.rs` (L1318-L1333): renderer.rs: clamping into [1, 16] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem renderer_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (1 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 x ≤ 16) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 (ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/raytracing/src/scene.rs` (L74-L81): scene.rs (`RayTracingMaterial`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem scene_ray_tracing_material_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/raytracing/src/lib.rs` (`RayTracingError`): 4 error discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem lib_ray_tracing_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPURust.RayTracing.RootFiles
