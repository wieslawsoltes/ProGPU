import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/text :: `hinted_replay` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Text.HintedReplayFiles

/-- `src/ProGPU.Rust/src/text/hinted_replay/paint.rs` (L44-L64): paint.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem hinted_replay_paint_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPURust.Text.HintedReplayFiles
