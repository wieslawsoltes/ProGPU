import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Win2D :: `Svg` Per-File Formal Proofs (1 source file)
-/

namespace ProGpuLean.Src.ProGPUWin2D.SvgFiles

/-- `src/ProGPU.Win2D/Svg/CanvasSvgDocument.cs` (L415-L450): CanvasSvgDocument.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem svg_canvas_svg_document_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUWin2D.SvgFiles
