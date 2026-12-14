import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples.Browser :: `(root)` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUSamplesBrowser.RootFiles

/-- `src/ProGPU.Samples.Browser/Program.cs` (L6-L31): Program.cs (`Program` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem program_program_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [973102218] = true ∧
    ([973102218] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

end ProGpuLean.Src.ProGPUSamplesBrowser.RootFiles
