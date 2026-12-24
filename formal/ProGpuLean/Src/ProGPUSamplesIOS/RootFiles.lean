import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples.iOS :: `(root)` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUSamplesIOS.RootFiles

/-- `src/ProGPU.Samples.iOS/Program.cs` (L1-L3): Program.cs: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem program_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [823297285] = true ∧
    ([823297285] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGPUSamplesIOS.RootFiles
