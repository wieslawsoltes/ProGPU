import ProGpuLean.Core.Models.GeometryPathAndRayTracing

/-!
  # ProGpuLean.Src.ProGpuRust.Mask
-/

namespace ProGpuLean.Geometry

def hitMaxResults : Nat := 256

theorem align16_multiple_and_ge (n : Nat) :
    n ≤ align16 n ∧ align16 n % 16 = 0 := by
  unfold align16
  omega

end ProGpuLean.Geometry
