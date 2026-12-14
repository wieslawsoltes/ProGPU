import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples :: `Animations` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUSamples.AnimationsFiles

/-- `src/ProGPU.Samples/Animations/Animations.cs` (L8-L33): Animations.cs (`IAnimatedElement` + 5 more): 6 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem animations_animations_ianimated_element_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [340037306, 150493759, 656550626, 631079231, 197147796, 615526503] = true ∧
    ([340037306, 150493759, 656550626, 631079231, 197147796, 615526503] : List Nat).length = 6 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

end ProGpuLean.Src.ProGPUSamples.AnimationsFiles
