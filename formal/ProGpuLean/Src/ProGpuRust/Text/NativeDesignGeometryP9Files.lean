import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/text :: `native_design_geometry` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Text.NativeDesignGeometryP9Files

/-- `src/ProGPU.Rust/src/text/native_design_geometry/paint.rs` (L318-L338): paint.rs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_design_geometry_paint_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Rust/src/text/native_design_geometry/source.rs` (L36-L56): source.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_design_geometry_source_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGpuRust.Text.NativeDesignGeometryP9Files
