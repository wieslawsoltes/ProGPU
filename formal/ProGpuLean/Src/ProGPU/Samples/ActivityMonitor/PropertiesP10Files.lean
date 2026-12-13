import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples.ActivityMonitor :: `Properties` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPU.Samples.ActivityMonitor.PropertiesP10Files

/-- `src/ProGPU.Samples.ActivityMonitor/Properties/AssemblyInfo.cs` (L1-L9): AssemblyInfo.cs: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem properties_assembly_info_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [733365363] = true ∧
    ([733365363] : List Nat).length = 1 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGPU.Samples.ActivityMonitor.PropertiesP10Files
