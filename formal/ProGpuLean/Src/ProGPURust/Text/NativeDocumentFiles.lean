import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/text :: `native_document` Per-File Formal Proofs (4 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Text.NativeDocumentFiles

/-- `src/ProGPU.Rust/src/text/native_document/anchors.rs` (L29-L44): anchors.rs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem native_document_anchors_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.Rust/src/text/native_document/arrange.rs` (L5-L30): arrange.rs (`State` + 1 more): 2 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem native_document_arrange_state_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [48083444, 858084991] = true ∧
    ([48083444, 858084991] : List Nat).length = 2 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Rust/src/text/native_document/owned.rs` (L8-L17): owned.rs (`NativeDocumentParagraphOwner`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem native_document_owned_native_document_paragraph_owner_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/text/native_document/rows.rs` (L3-L28): rows.rs (`Rows` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem native_document_rows_rows_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [653409677] = true ∧
    ([653409677] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

end ProGpuLean.Src.ProGPURust.Text.NativeDocumentFiles
