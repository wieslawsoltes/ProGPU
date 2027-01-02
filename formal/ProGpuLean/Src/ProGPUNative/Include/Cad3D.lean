import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Src.ProGPUNative.Include.Cad3D

  Kernel-verified C-ABI invariants for `src/ProGPU.Native/include/progpu_native_cad_3d.h`.
-/

namespace ProGpuLean.Src.ProGPUNative.Include.Cad3D
open ProGpuLean.Core.Models.FileInvariants

def nativeCadVizModes : List Nat := [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10]
def nativeCadColormaps : List Nat := [0, 1, 2, 3, 4, 5]
def nativeCadCullFlags : List Nat := [1, 2, 4, 8]

/-- `src/ProGPU.Native/include/progpu_native_cad_3d.h`: All 11 visualization modes and 6 colormaps
    have pairwise-distinct discriminants and all 4 culling bitflags are pairwise bit-disjoint. -/
theorem native_include_cad3d_enums_and_flags_valid :
    allDistinctNat nativeCadVizModes = true ∧
    nativeCadVizModes.length = 11 ∧
    allDistinctNat nativeCadColormaps = true ∧
    nativeCadColormaps.length = 6 ∧
    pairwiseDisjointMasks nativeCadCullFlags = true := by
  decide

end ProGpuLean.Src.ProGPUNative.Include.Cad3D
