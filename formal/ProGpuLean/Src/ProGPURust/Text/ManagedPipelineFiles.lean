import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/text :: `managed_pipeline` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Text.ManagedPipelineFiles

/-- `src/ProGPU.Rust/src/text/managed_pipeline/output.rs` (L18-L38): output.rs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem managed_pipeline_output_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGPURust.Text.ManagedPipelineFiles
