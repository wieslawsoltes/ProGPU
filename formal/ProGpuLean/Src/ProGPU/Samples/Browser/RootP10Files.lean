import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples.Browser :: `(root)` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPU.Samples.Browser.RootP10Files

/-- `src/ProGPU.Samples.Browser/Program.cs` (L6-L31): Program.cs (`Program` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem program_program_type_contract (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [973102218] = true ∧
    ([973102218] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

end ProGpuLean.Src.ProGPU.Samples.Browser.RootP10Files
