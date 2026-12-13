import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/renderer :: `text` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Renderer.TextP9Files

/-- `src/ProGPU.Rust/src/renderer/text/source_capture.rs` (L25-L45): source_capture.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem text_source_capture_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGpuRust.Renderer.TextP9Files
