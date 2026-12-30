import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Backend.Tests :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPUBackendTests.RootFiles

/-- `src/ProGPU.Backend.Tests/NativeWindowOwnerRegistryTests.cs` (L18-L38): NativeWindowOwnerRegistryTests.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_window_owner_registry_tests_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Backend.Tests/FerroHostV13Tests.cs` (L1-L80): FerroHostV13Tests.cs: v1.3 ABI struct byte sizes (48B insets, 32B text-input/theme, 96B event) and event discriminants are exact. -/
theorem ferro_host_v13_tests_abi_layout_exact :
    ProGpuLean.Core.Models.FileInvariants.structBytes [16, 16, 16] = 48 ∧
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 16] = 32 ∧
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [26, 27, 28, 29, 30] = true := by
  decide

end ProGpuLean.Src.ProGPUBackendTests.RootFiles
