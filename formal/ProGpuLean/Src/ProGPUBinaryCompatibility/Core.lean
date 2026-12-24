/-!
  # ProGpuLean.Src.ProGPUBinaryCompatibility.Core
-/

namespace ProGpuLean.Src.ProGPUBinaryCompatibility.Core

/-- `ProGPU.BinaryCompatibility.targets` opt-in payload gate. -/
def binaryCompatValid (enabled hasSkiaDll : Bool) : Bool :=
  !enabled || hasSkiaDll

theorem binary_compat_opt_in_requires_payload (hasSkiaDll : Bool) :
    binaryCompatValid true hasSkiaDll = hasSkiaDll ∧
    binaryCompatValid false hasSkiaDll = true := by
  cases hasSkiaDll <;> exact ⟨rfl, rfl⟩

end ProGpuLean.Src.ProGPUBinaryCompatibility.Core
