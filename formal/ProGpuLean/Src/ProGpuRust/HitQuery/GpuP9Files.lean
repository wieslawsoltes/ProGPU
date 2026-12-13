import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/hit_query :: `gpu` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.HitQuery.GpuP9Files

/-- `src/ProGPU.Rust/src/hit_query/gpu/native_readback.rs` (L97-L112): native_readback.rs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem gpu_native_readback_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.FileInvariants.alignUp n a ∧ ProGpuLean.Core.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.FileInvariants.alignUp (ProGpuLean.Core.FileInvariants.alignUp n a) a = ProGpuLean.Core.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.FileInvariants.alignUp_ge ha, ProGpuLean.Core.FileInvariants.alignUp_dvd ha, ProGpuLean.Core.FileInvariants.alignUp_idempotent ha⟩

/-- `src/ProGPU.Rust/src/hit_query/gpu/pipeline.rs` (L46-L66): pipeline.rs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem gpu_pipeline_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGpuRust.HitQuery.GpuP9Files
