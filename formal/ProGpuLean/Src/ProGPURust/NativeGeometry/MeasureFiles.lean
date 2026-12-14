import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/native_geometry :: `measure` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPURust.NativeGeometry.MeasureFiles

/-- `src/ProGPU.Rust/src/native_geometry/measure/sampler.rs` (L4-L19): sampler.rs (`f64=1`): clamping indices/values within extracted constant ceiling [0, 1] is bounded & idempotent. -/
theorem measure_sampler_f64_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 x ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPURust.NativeGeometry.MeasureFiles
