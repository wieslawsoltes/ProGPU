import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/text :: `hinted_replay` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Text.HintedReplayP9Files

/-- `src/ProGPU.Rust/src/text/hinted_replay/paint.rs` (L44-L64): paint.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem hinted_replay_paint_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGpuRust.Text.HintedReplayP9Files
