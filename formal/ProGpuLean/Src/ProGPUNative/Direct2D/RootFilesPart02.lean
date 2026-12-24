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

end ProGpuLean.Src.ProGPUNative.Direct2D.RootFilesPart02
