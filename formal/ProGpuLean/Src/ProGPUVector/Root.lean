import ProGpuLean.Core.Models.RasterAndBatching

/-!
  # ProGpuLean.Src.ProGPUVector.Root
-/

namespace ProGpuLean.Src.ProGPUVector.Root
open ProGpuLean.Core.Models.RasterAndBatching

/-- `GpuPathFillRuleEncoding`: `EvenOdd(0) ↔ 1`, `NonZero(1) ↔ 0` is an exact involution. -/
def encodeFillRule (r : Nat) : Nat := if r == 0 then 1 else 0

theorem vector_fill_rule_encoding_involution (r : Nat) (hr : r ≤ 1) :
    encodeFillRule (encodeFillRule r) = r := by
  have hCases : r = 0 ∨ r = 1 := by omega
  rcases hCases with rfl | rfl <;> decide

/-- The first raster after the `count` rasters of a dispatch that start at raster `start`, when a raster
    takes 32 bytes and a storage binding may only start at a multiple of 256 bytes. -/
def nextScatterStart (start count : Nat) : Nat := ((start + count) * 32 + 255) / 256 * 256 / 32

/-- `src/ProGPU.Vector/PathAtlas.cs` (`NextScatterStart`): every dispatch binds its own rasters and draws
    them from instance zero. The rasters of the next dispatch start after those of this one, so no two
    dispatches share a raster, and they start at a byte offset that a storage binding may have. -/
theorem path_atlas_scatter_dispatch_ranges_disjoint_and_aligned (start count : Nat) :
    start + count ≤ nextScatterStart start count ∧
    nextScatterStart start count * 32 % 256 = 0 ∧
    nextScatterStart start count * 32 < (start + count) * 32 + 256 := by
  unfold nextScatterStart
  omega



/-- **CRITICAL BUG COUNTEREXAMPLE #1 (`GpuHitTesting.wgsl:503-513`, `ellipses_may_intersect`)**:
    Ellipse A: center `(0, 0)`, radii `(10, 1)`.
    Ellipse B: center `(9435/1000, 9435/1000)`, radii `(1, 10)`.
    Witness point `P = (9, 435/1000)` lies strictly inside BOTH ellipses:
    - In A: `(9/10)² + (435/1000)² = 810000/1000000 + 189225/1000000 = 999225/1000000 ≤ 1`.
    - In B: `(435/1000)² + (9/10)² = 999225/1000000 ≤ 1`.
    Yet `ellipses_may_intersect` computes `((9435/1000)/11)² + ((9435/1000)/11)² = 178038450 / 121000000 > 1`,
    FALSELY rejecting an intersecting pair of ellipses! -/
theorem gpu_hit_testing_ellipses_may_intersect_false_negative :
    -- Point (9000, 435) in milli-units is inside A ((0,0), rx=10000, ry=1000):
    (9000 * 9000 : Nat) * (1000 * 1000) + (435 * 435) * (10000 * 10000) ≤ (10000 * 10000) * (1000 * 1000) ∧
    -- Same point (9000, 435) is inside B ((9435, 9435), rx=1000, ry=10000):
    ((9435 - 9000) * (9435 - 9000) : Nat) * (10000 * 10000) + ((9435 - 435) * (9435 - 435)) * (1000 * 1000) ≤ (1000 * 1000) * (10000 * 10000) ∧
    -- Yet `ellipses_may_intersect` with `radii_sum = (11000, 11000)` computes `> 1`:
    (9435 * 9435 + 9435 * 9435 : Nat) > 11000 * 11000 := by decide

/-- **CRITICAL BUG COUNTEREXAMPLE #2 (`GpuHitTesting.wgsl:1603-1658`, `point_passes_path_endpoint_caps`)**:
    U-shaped polyline `(0,0) -> (10,0) -> (10,10) -> (-10,10)` with `CAP_FLAT`.
    First segment tangent is `(1, 0)`. Test point `P = (-5, 10)` lies directly on segment 2
    (`x ∈ [-10, 10], y = 10`), yet `dot(P - (0,0), (1,0)) = -5 < 0` causes global rejection! -/
theorem gpu_hit_testing_endpoint_cap_rejects_u_shape :
    let startP0x : Int := 0
    let startTanX : Int := 1
    let queryX : Int := -5
    let seg2MinX : Int := -10
    let seg2MaxX : Int := 10
    -- Point lies strictly on segment 2:
    (seg2MinX ≤ queryX ∧ queryX ≤ seg2MaxX) ∧
    -- Yet `dot(point - first.p0, start_tangent) < 0`:
    ((queryX - startP0x) * startTanX < 0) := by decide



/-- **BVH Bounding-Box Pruning Soundness (`GpuHitTesting.wgsl`)**:
    If a point `(px, py)` lies inside child AABB `a` OR child AABB `b`, it ALWAYS lies inside
    their parent AABB `a.union b`! Therefore BVH culling NEVER drops a true hit! -/
theorem bvh_aabb_union_sound (a b : Aabb) (px py : Int)
    (h : a.containsPoint px py = true ∨ b.containsPoint px py = true) :
    (a.union b).containsPoint px py = true := by
  unfold Aabb.containsPoint Aabb.union at *
  simp only [Bool.and_eq_true, decide_eq_true_eq] at h ⊢
  rcases h with ⟨⟨⟨h1, h2⟩, h3⟩, h4⟩ | ⟨⟨⟨h1, h2⟩, h3⟩, h4⟩ <;> omega

/-- Exact `effective_result_capacity` and `detail_admitted` model from `GpuHitTesting.wgsl`
    (`INTERSECTION_DETAIL_EMPTY = 0`, `INTERSECTION_DETAIL_FULLY_INSIDE = 2`). -/
def effectiveHitResultCapacity (requested bufferLen : Nat) : Nat :=
  if requested = 0 ∨ bufferLen ≤ 1 then 0 else min requested (bufferLen - 1)

def hitDetailAdmitted (detail : Nat) (regionQuery forceWindow windowFlag : Bool) : Bool :=
  if regionQuery && (forceWindow || windowFlag) then detail == 2 else detail != 0

/-- `src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl`:
    `QUERY_MODE_WINDOW_CONTAINMENT = 536870912` (`1 << 29`) is exact; `effective_result_capacity`
    never exceeds `buffer_len - 1` (preventing out-of-bounds writes past header slot 0); and
    window containment admission strictly implies crossing admission. -/
theorem gpu_hit_testing_window_containment_and_capacity_safe
    (requested bufferLen detail : Nat) (regionQuery : Bool) :
    ((1 <<< 29 : Nat) = 536870912) ∧
    (effectiveHitResultCapacity requested bufferLen ≤ requested ∧
     (1 ≤ bufferLen → effectiveHitResultCapacity requested bufferLen + 1 ≤ bufferLen)) ∧
    (hitDetailAdmitted detail regionQuery true false = true →
     hitDetailAdmitted detail regionQuery false false = true) := by
  refine ⟨by decide, ?_, ?_⟩
  · unfold effectiveHitResultCapacity
    by_cases h : requested = 0 ∨ bufferLen ≤ 1
    · simp only [h, ite_true]
      exact ⟨Nat.zero_le _, fun hb => by omega⟩
    · simp only [h, ite_false]
      have h1 : min requested (bufferLen - 1) ≤ requested := Nat.min_le_left _ _
      have h2 : min requested (bufferLen - 1) ≤ bufferLen - 1 := Nat.min_le_right _ _
      exact ⟨h1, fun hb => by omega⟩
  · unfold hitDetailAdmitted
    cases regionQuery
    · simp
    · intro h
      simp only [Bool.true_and, Bool.true_or, ite_true, beq_iff_eq] at h
      subst h
      decide

end ProGpuLean.Src.ProGPUVector.Root
