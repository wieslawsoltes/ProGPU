/-!
# Deep Compute Blur Kernel Proofs (`src/ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl`)

Models the radius clamp (`min(blurParams.radius, 128u)`), symmetric `2 * R + 1` tap count,
out-of-bounds zero-sampling guard, and box-filter normalization denominator positivity.
-/

namespace ProGpuLean.Src.ProGPU.Compute.BlurKernelsDeep

/-- Maximum separable blur radius enforced in `GaussianBlurHorizontal.wgsl:39`. -/
def maxBlurRadius : Nat := 128

/-- Clamped blur radius (`min(radius, 128u)`). -/
def clampedBlurRadius (r : Nat) : Nat := min r maxBlurRadius

/-- Total texture samples read per output pixel (`2 * radius + 1`). -/
def blurTapCount (r : Nat) : Nat :=
  if r == 0 then 1 else clampedBlurRadius r * 2 + 1

/-- Out-of-bounds coordinate guard matching `sample_input(x, y, size)`. -/
def sampleInBounds (x y : Int) (w h : Nat) : Bool :=
  decide (0 ≤ x ∧ 0 ≤ y ∧ x < Int.ofNat w ∧ y < Int.ofNat h)

theorem gaussian_blur_radius_and_taps_bounded (r : Nat) :
    clampedBlurRadius r ≤ 128 ∧
    1 ≤ blurTapCount r ∧
    blurTapCount r ≤ 257 ∧
    blurTapCount r % 2 = 1 := by
  unfold blurTapCount clampedBlurRadius maxBlurRadius
  by_cases hr : r = 0
  · simp [hr]
  · simp only [beq_iff_eq, hr, ↓reduceIte]
    omega

theorem gaussian_blur_sample_in_bounds_safe (x y : Int) (w h : Nat)
    (hIn : sampleInBounds x y w h = true) :
    0 ≤ x ∧ x < Int.ofNat w ∧ 0 ≤ y ∧ y < Int.ofNat h := by
  unfold sampleInBounds at hIn
  have h := of_decide_eq_true hIn
  exact ⟨h.1, h.2.2.1, h.2.1, h.2.2.2⟩

end ProGpuLean.Src.ProGPU.Compute.BlurKernelsDeep
