/-!
  # ProGpuLean.Src.ProGPU.BinaryCompatibilityTransitive
-/

namespace ProGpuLean.BinaryCompat.BuildTransitive

def resolveTargets (isTransitive : Bool) (directGraph : Nat) : Nat :=
  if isTransitive then directGraph else directGraph

theorem binary_compat_transitive_forwards_direct_targets (directGraph : Nat) :
    resolveTargets true directGraph = resolveTargets false directGraph := rfl

end ProGpuLean.BinaryCompat.BuildTransitive
