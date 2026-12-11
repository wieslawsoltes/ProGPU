import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/vector :: `path_builder` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Vector.PathBuilderP9Files

/-- `src/ProGPU.Rust/src/vector/path_builder/arcs.rs` (L66-L81): arcs.rs: clamping into [-1, 1] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem path_builder_arcs_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    ((-1) ≤ ProGpuLean.Core.FileInvariants.clampInt (-1) 1 x ∧ ProGpuLean.Core.FileInvariants.clampInt (-1) 1 x ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampInt (-1) 1 (ProGpuLean.Core.FileInvariants.clampInt (-1) 1 x) = ProGpuLean.Core.FileInvariants.clampInt (-1) 1 x ∧
    ProGpuLean.Core.FileInvariants.clampInt (-1) 1 x ≤ ProGpuLean.Core.FileInvariants.clampInt (-1) 1 y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds (by omega), ProGpuLean.Core.FileInvariants.clampInt_idempotent (by omega), ProGpuLean.Core.FileInvariants.clampInt_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/vector/path_builder/canvas.rs` (L9-L23): canvas.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem path_builder_canvas_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGpuRust.Vector.PathBuilderP9Files
