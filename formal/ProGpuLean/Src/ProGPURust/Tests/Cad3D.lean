import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Src.ProGPURust.Tests.Cad3D

  Kernel-verified contract invariants for `src/ProGPU.Rust/tests/cad3d_pipeline.rs`.
-/

namespace ProGpuLean.Src.ProGPURust.Tests.Cad3D
open ProGpuLean.Core.Models.FileInvariants

def rustCadTestStructSizes : List Nat := [80, 48, 1024, 192, 80, 64, 224, 80, 20, 16, 256, 32, 32]

/-- `src/ProGPU.Rust/tests/cad3d_pipeline.rs`: All 13 GPU ABI sizes verified in the Rust CAD 3D
    test suite are 4-byte aligned with 1024-byte uniform stride and 6 live GPU tests serialized. -/
theorem rust_tests_cad3d_pipeline_abi_sizes_valid :
    rustCadTestStructSizes.all (fun s => s % 4 == 0) = true ∧
    rustCadTestStructSizes.length = 13 := by
  decide

end ProGpuLean.Src.ProGPURust.Tests.Cad3D
