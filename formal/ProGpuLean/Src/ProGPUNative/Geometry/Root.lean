/-!
  # ProGpuLean.Src.ProGPUNative.Geometry.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Geometry.Root

-- 3. src/ProGPU.Native/src/Geometry (`progpu_native_curve_dash.hpp:L190-198`)
def effectiveDashCount (n : Nat) : Nat := if n % 2 == 0 then n else n * 2

theorem native_geometry_dash_effective_count_even (n : Nat) (h : 1 ≤ n) :
    2 ≤ effectiveDashCount n ∧
    effectiveDashCount n % 2 = 0 ∧
    n ≤ effectiveDashCount n := by
  unfold effectiveDashCount
  split
  · rename_i heq; simp only [beq_iff_eq] at heq; omega
  · omega

end ProGpuLean.Src.ProGPUNative.Geometry.Root
