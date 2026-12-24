import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/renderer :: `text` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Renderer.TextFiles

/-- `src/ProGPU.Rust/src/renderer/text/source_capture.rs` (L25-L45): source_capture.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem text_source_capture_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPURust.Renderer.TextFiles
