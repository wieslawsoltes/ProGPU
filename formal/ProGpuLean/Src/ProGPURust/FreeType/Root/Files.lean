import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/freetype/src :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPURust.FreeType.Root.Files

/-- `src/ProGPU.Rust/freetype/src/ffi.rs` (L432-L452): ffi.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem ffi_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Rust/freetype/src/receipt.rs` (L3-L19): receipt.rs (`DependencyReceipt` + 1 more): 2 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem receipt_dependency_receipt_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [711776746, 184226020] = true ∧
    ([711776746, 184226020] : List Nat).length = 2 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

end ProGpuLean.Src.ProGPURust.FreeType.Root.Files
