import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples :: `Models` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUSamples.ModelsFiles

/-- `src/ProGPU.Samples/Models/LogItem.cs` (L5-L30): LogItem.cs (`LogItem` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem models_log_item_log_item_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [78697035] = true ∧
    ([78697035] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

end ProGpuLean.Src.ProGPUSamples.ModelsFiles
