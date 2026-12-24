/-!
  # ProGpuLean.Src.ProGPUNative.Mil.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Mil.Root

-- 5. src/ProGPU.Native/src/Mil (`progpu_native_cache_raster_frame.hpp:L36-54`)
def milCacheRasterAxis (integer : Nat) (inc : Bool) (limit maxU32 : Nat) : Option Nat :=
  if inc && integer == maxU32 then none
  else
    let rounded := integer + if inc then 1 else 0
    if rounded == 0 || limit == 0 then none
    else some (min rounded limit)

theorem native_mil_cache_raster_axis_bounded (integer limit maxU32 px : Nat) (inc : Bool)
    (h : milCacheRasterAxis integer inc limit maxU32 = some px) :
    1 ≤ px ∧ px ≤ limit := by
  unfold milCacheRasterAxis at h
  by_cases h1 : (inc && integer == maxU32) = true
  · simp [h1] at h
  · have h1f : (inc && integer == maxU32) = false := Bool.eq_false_iff.mpr h1
    simp only [h1f, Bool.false_eq_true, ↓reduceIte] at h
    by_cases h2 : ((integer + if inc then 1 else 0) == 0 || limit == 0) = true
    · simp [h2] at h
    · have h2f : ((integer + if inc then 1 else 0) == 0 || limit == 0) = false := Bool.eq_false_iff.mpr h2
      simp only [h2f, Bool.false_eq_true, ↓reduceIte, Option.some.injEq] at h
      subst h
      simp only [Bool.or_eq_true, beq_iff_eq, not_or] at h2
      omega

end ProGpuLean.Src.ProGPUNative.Mil.Root
