import ProGpuLean.Core.Models.GeometryPathAndRayTracing

/-!
  # ProGpuLean.Src.ProGPURust.Mask.Root
-/

namespace ProGpuLean.Src.ProGPURust.Mask.Root
open ProGpuLean.Core.Models.GeometryPathAndRayTracing

def hitMaxResults : Nat := 256

theorem align16_multiple_and_ge (n : Nat) :
    n ≤ align16 n ∧ align16 n % 16 = 0 := by
  unfold align16
  omega

end ProGpuLean.Src.ProGPURust.Mask.Root
