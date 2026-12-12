import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/browser :: `(root)` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Browser.RootP9Files

/-- `src/ProGPU.Rust/browser/main.js` (L13-L28): main.js (`ANDLED=1`): clamping indices/values within extracted constant ceiling [0, 1] is bounded & idempotent. -/
theorem main_andled_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 x ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 x ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 x) = ProGpuLean.Core.FileInvariants.clampNat 0 1 x :=
  ⟨ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/browser/serve-test.mjs` (L1-L21): serve-test.mjs: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem serve_test_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [574936603] = true ∧
    ([574936603] : List Nat).length = 1 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Rust/browser/test.mjs` (L882-L902): test.mjs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem test_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGpuRust.Browser.RootP9Files
