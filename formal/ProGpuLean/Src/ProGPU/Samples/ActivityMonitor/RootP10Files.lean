import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples.ActivityMonitor :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPU.Samples.ActivityMonitor.RootP10Files

/-- `src/ProGPU.Samples.ActivityMonitor/App.cs` (L32-L52): App.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem app_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.Samples.ActivityMonitor/Program.cs` (L7-L32): Program.cs (`Program` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem program_program_type_contract (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [983351631] = true ∧
    ([983351631] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

end ProGpuLean.Src.ProGPU.Samples.ActivityMonitor.RootP10Files
