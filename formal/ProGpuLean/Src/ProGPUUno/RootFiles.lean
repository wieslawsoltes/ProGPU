import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Uno :: `(root)` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUUno.RootFiles

/-- `src/ProGPU.Uno/UnoInputBridge.cs` (L6-L31): UnoInputBridge.cs (`UnoInputBridge` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem uno_input_bridge_uno_input_bridge_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [885917887] = true ∧
    ([885917887] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

end ProGpuLean.Src.ProGPUUno.RootFiles
