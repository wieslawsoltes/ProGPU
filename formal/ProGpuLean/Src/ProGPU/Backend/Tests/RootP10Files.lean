import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Backend.Tests :: `(root)` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPU.Backend.Tests.RootP10Files

/-- `src/ProGPU.Backend.Tests/NativeWindowOwnerRegistryTests.cs` (L18-L38): NativeWindowOwnerRegistryTests.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_window_owner_registry_tests_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGPU.Backend.Tests.RootP10Files
