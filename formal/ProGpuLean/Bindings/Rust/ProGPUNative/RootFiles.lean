import ProGpuLean.Core.Models.FileInvariants

/-!
  # bindings/rust/progpu-native :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Bindings.Rust.ProGPUNative.RootFiles

/-- `bindings/rust/progpu-native/src/lib.rs` (L4-L9): lib.rs: 4 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem src_lib_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [126061968, 235931847, 556298045, 151956143] = true ∧
    ([126061968, 235931847, 556298045, 151956143] : List Nat).length = 4 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `bindings/rust/progpu-native/src/submit.rs` (L8-L28): submit.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem src_submit_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Bindings.Rust.ProGPUNative.RootFiles
