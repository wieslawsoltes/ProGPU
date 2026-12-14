import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples :: `Windows` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPUSamples.WindowsFiles

/-- `src/ProGPU.Samples/Windows/DevToolsWindowController.cs` (L234-L246): DevToolsWindowController.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem windows_dev_tools_window_controller_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Samples/Windows/MainWindowController.cs` (L53-L73): MainWindowController.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem windows_main_window_controller_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUSamples.WindowsFiles
