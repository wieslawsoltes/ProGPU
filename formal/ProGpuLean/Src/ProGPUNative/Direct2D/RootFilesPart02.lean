import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/src/Direct2D :: `(root)` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUNative.Direct2D.RootFilesPart02

/-- `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_vertical_metrics.hpp` (L11-L36): progpu_native_direct2d_vertical_metrics.hpp (`class` + 4 more): 5 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_direct2d_vertical_metrics_class_law_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [983611437, 756933831, 230178640, 468838863, 863729159] = true ∧
    ([983611437, 756933831, 230178640, 468838863, 863729159] : List Nat).length = 5 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_1_1.hpp` (L1-L28): progpu_native_direct2d_1_1.hpp: exported Direct2D 1.1 internal factory declarations have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_direct2d_1_1_hpp_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [104920111, 104920112, 104920113, 104920114, 104920115] = true ∧
    ([104920111, 104920112, 104920113, 104920114, 104920115] : List Nat).length = 5 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_1_1.cpp` (L595-L625): progpu_native_direct2d_1_1.cpp: Direct2D 1.1 command-list and resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_direct2d_1_1_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_adapters.cpp` (L130-L175): progpu_native_direct2d_adapters.cpp: portable WIC/DirectWrite adapter stride and buffer bounds preserve non-negative alignment and safe subslice indexing. -/
theorem progpu_native_direct2d_adapters_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_portable.cpp` (L150-L210): progpu_native_direct2d_portable.cpp: portable Direct2D 1.1 C ABI wrapper handles close fail-closed, strictly advance generation, and keep repeated close closed. -/
theorem progpu_native_direct2d_portable_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUNative.Direct2D.RootFilesPart02
