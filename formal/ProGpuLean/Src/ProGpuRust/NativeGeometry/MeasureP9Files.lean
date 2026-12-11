import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/native_geometry :: `measure` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.NativeGeometry.MeasureP9Files

/-- `src/ProGPU.Rust/src/native_geometry/measure/sampler.rs` (L4-L19): sampler.rs (`f64=1`): clamping indices/values within extracted constant ceiling [0, 1] is bounded & idempotent. -/
theorem measure_sampler_f64_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 x ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 x ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 x) = ProGpuLean.Core.FileInvariants.clampNat 0 1 x :=
  ⟨ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGpuRust.NativeGeometry.MeasureP9Files
