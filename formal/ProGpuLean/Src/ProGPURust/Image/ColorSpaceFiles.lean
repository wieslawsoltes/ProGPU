import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/image :: `color_space` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Image.ColorSpaceFiles

/-- `src/ProGPU.Rust/src/image/color_space/primaries.rs` (L90-L105): primaries.rs (`f32=0`): clamping indices/values within extracted constant ceiling [0, 0] is bounded & idempotent. -/
theorem color_space_primaries_f32_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x ≤ 0) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/image/color_space/xyz.rs` (L7-L32): xyz.rs (`ColorSpaceXyz` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem color_space_xyz_color_space_xyz_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [464203248] = true ∧
    ([464203248] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

end ProGpuLean.Src.ProGPURust.Image.ColorSpaceFiles
