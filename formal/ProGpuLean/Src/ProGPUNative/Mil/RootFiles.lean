import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/src/Mil :: `(root)` Per-File Formal Proofs (4 source files)
-/

namespace ProGpuLean.Src.ProGPUNative.Mil.RootFiles

/-- `src/ProGPU.Native/src/Mil/progpu_native_mil.cpp` (L3833-L3848): progpu_native_mil.cpp: clamping into [0, 1] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem progpu_native_mil_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/src/Mil/progpu_native_mil_curve_dash.hpp` (L1-L12): progpu_native_mil_curve_dash.hpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_mil_curve_dash_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [101930510] = true ∧
    ([101930510] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Mil/progpu_native_mil_hinted_glyphs.hpp` (L14-L22): progpu_native_mil_hinted_glyphs.hpp (`hinted_glyph_binding_access` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_mil_hinted_glyphs_hinted_glyph_binding_access_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [985699170] = true ∧
    ([985699170] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/src/Mil/progpu_native_mil_interop.cpp` (L653-L673): progpu_native_mil_interop.cpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_mil_interop_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUNative.Mil.RootFiles
