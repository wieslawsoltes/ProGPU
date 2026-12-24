import ProGpuLean.Core.Models.NativeAndRustUnits

/-!
  # ProGpuLean.Src.ProGPURust.RayTracing.Root
-/

namespace ProGpuLean.Src.ProGPURust.RayTracing.Root
open ProGpuLean.Core.Models.NativeAndRustUnits

def rtBvhMaxDepth : Nat := 28

def rtBvhStackCap : Nat := 32

def rtBvhLeafMax : Nat := 4

/-- Traversal stack capacity `32` strictly accommodates `MAX_DEPTH = 28` plus root/sibling headroom. -/
theorem rt_bvh_stack_accommodates_max_depth : rtBvhMaxDepth + 2 ≤ rtBvhStackCap := by decide

/-- Sign-preserving safe inverse direction (models the Rust CPU BVH fix matching WGSL `RayTracingComputeBvh.wgsl`):
    for `|d| < eps`, replaces with `+big` when `d ≥ 0` and `-big` when `d < 0` so slab ordering never flips sign! -/
def safeInvDirSign (dSignNonNeg : Bool) : Int :=
  if dSignNonNeg then 100000000 else -100000000

/-- For a ray starting at `origin > boxMax` moving negatively (`dSignNonNeg = false`),
    sign-preserving `safeInvDirSign false = -10^8` gives POSITIVE entry time `t_enter = (boxMax - origin) * (-10^8) > 0`,
    whereas dropping the sign (`+10^8`) gave a NEGATIVE slab interval causing a false-negative miss! -/
theorem rt_bvh_negative_tiny_dir_preserves_positive_hit_slab (origin boxMin boxMax : Int)
    (hBox : boxMin < boxMax) (hOrig : boxMax < origin) :
    let inv := safeInvDirSign false
    let tMin := (boxMin - origin) * inv
    let tMax := (boxMax - origin) * inv
    0 < tMax ∧ tMax < tMin := by
  simp only [safeInvDirSign, Bool.false_eq_true, ↓reduceIte]
  rw [Int.sub_mul, Int.sub_mul]
  omega

/-- Möller–Trumbore barycentric coordinate conservation: `u ≥ 0 ∧ v ≥ 0 ∧ u + v ≤ S → w = S - u - v ∈ [0, S]`. -/
theorem rt_barycentric_valid (u v scale : Int) (hu : 0 ≤ u) (hv : 0 ≤ v) (huv : u + v ≤ scale) :
    let w := scale - u - v
    0 ≤ w ∧ w ≤ scale ∧ u + v + w = scale := by
  omega

end ProGpuLean.Src.ProGPURust.RayTracing.Root
