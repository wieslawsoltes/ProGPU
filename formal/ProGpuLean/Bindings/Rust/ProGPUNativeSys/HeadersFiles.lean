import ProGpuLean.Core.Models.FileInvariants

/-!
  # bindings/rust/progpu-native-sys :: `headers` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Bindings.Rust.ProGPUNativeSys.HeadersFiles

/-- `bindings/rust/progpu-native-sys/headers/webgpu.h` (L357-L370): webgpu.h: 7 extracted bitflag masks are pairwise disjoint (m_i &&& m_j = 0) and pairwise distinct. -/
theorem headers_webgpu_bitflags_pairwise_disjoint :
    ProGpuLean.Core.Models.FileInvariants.pairwiseDisjointMasks [1, 2, 4, 8, 16, 32, 64] = true ∧
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [1, 2, 4, 8, 16, 32, 64] = true ∧
    ([1, 2, 4, 8, 16, 32, 64] : List Nat).length = 7 :=
  by decide

end ProGpuLean.Bindings.Rust.ProGPUNativeSys.HeadersFiles
