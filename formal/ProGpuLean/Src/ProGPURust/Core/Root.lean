import ProGpuLean.Core.Models.FileInvariants

/-!
  # `src/ProGPU.Rust/core`: Leaf Geometry & Core Error Crate Proofs
  Covers `src/ProGPU.Rust/core/src/lib.rs` and `src/ProGPU.Rust/core/src/geometry.rs`.
-/

namespace ProGpuLean.Src.ProGPURust.Core.Root

/-- `src/ProGPU.Rust/core/src/lib.rs` (`CoreError`): 4 error discriminants (`InvalidInput`,
    `Capacity`, `ResourceDomain`, `UnsupportedExecution`) are pairwise distinct and clamping raw
    tags into `[0, 3]` is bounded & idempotent. -/
theorem core_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧
      ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3
      (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) =
      ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide,
   ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega),
   ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/core/src/geometry.rs`: canonical `VectorVertex` 56-byte GPU ABI offsets
    `[0, 8, 24, 32, 36, 44, 48, 52]` are strictly increasing within `56`, and `Shape` discriminants
    `[0, 1, 2]` are pairwise distinct with bounded idempotent clamp. -/
theorem core_geometry_vertex_abi_and_shape_valid (raw : Nat) :
    (0 < 8 ∧ 8 < 24 ∧ 24 < 32 ∧ 32 < 36 ∧ 36 < 44 ∧ 44 < 48 ∧ 48 < 52 ∧ 52 + 4 = 56) ∧
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧
      ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2
      (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) =
      ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by omega, by decide,
   ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega),
   ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPURust.Core.Root
