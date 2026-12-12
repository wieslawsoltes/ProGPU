/-!
  # ProGpuLean.Core.Models.GeometryPathAndRayTracing
-/

namespace ProGpuLean.Geometry

def align16 (n : Nat) : Nat := ((n + 15) / 16) * 16

end ProGpuLean.Geometry
