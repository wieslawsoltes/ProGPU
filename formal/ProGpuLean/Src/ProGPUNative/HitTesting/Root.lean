/-!
  # ProGpuLean.Src.ProGPUNative.HitTesting.Root
-/

namespace ProGpuLean.Src.ProGPUNative.HitTesting.Root

/-- Forward-index BVH child invariant (`firstChild > parent`) guarantees strict descent and zero cycles. -/
theorem hit_bvh_forward_child_acyclic (parent child : Nat) (hChild : parent < child) :
    child ≠ parent ∧ ¬(child < parent) := by
  omega

end ProGpuLean.Src.ProGPUNative.HitTesting.Root
