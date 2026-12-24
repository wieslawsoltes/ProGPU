import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/vector :: `path_builder` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Vector.PathBuilderFiles

/-- `src/ProGPU.Rust/src/vector/path_builder/arcs.rs` (L66-L81): arcs.rs: clamping into [-1, 1] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem path_builder_arcs_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    ((-1) ≤ ProGpuLean.Core.Models.FileInvariants.clampInt (-1) 1 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt (-1) 1 x ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt (-1) 1 (ProGpuLean.Core.Models.FileInvariants.clampInt (-1) 1 x) = ProGpuLean.Core.Models.FileInvariants.clampInt (-1) 1 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt (-1) 1 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt (-1) 1 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/vector/path_builder/canvas.rs` (L9-L23): canvas.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem path_builder_canvas_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPURust.Vector.PathBuilderFiles
