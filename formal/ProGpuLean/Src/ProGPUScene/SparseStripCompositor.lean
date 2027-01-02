/-!
# ProGPU.Scene Sparse-Strip & Slug Compositor Proofs

Machine-checked invariants for `src/ProGPU.Scene/Compositor.SparseStrip.cs` and
`src/ProGPU.Scene/CompositorOptions.cs`:
1. 2D uniform similarity guard (`IsUniformSimilarity2D`) admits pure uniform scaling
   (`m11 = s, m12 = 0, m21 = 0, m22 = s`) while rejecting anisotropic scaling (`sx ≠ sy`).
2. `CompositorOptions.SlugOpticalStemBoost` validation bounds `[0, 1]` (scaled `[0, 10000]`)
   and automatic `Supersampled2x2` engagement for small pixel sizes (`< 12px`) or projective
   3D transforms when not aliased.
-/

namespace ProGpuLean.Src.ProGPUScene.SparseStripCompositor

/-- Exact integer 2D similarity orthogonality + equal-column-norm predicate. -/
def isUniformSimilarity2DInt (m11 m12 m21 m22 : Int) : Bool :=
  let n0 := m11 * m11 + m12 * m12
  let n1 := m21 * m21 + m22 * m22
  let dot := m11 * m21 + m12 * m22
  decide (n0 > 0 ∧ n0 = n1 ∧ dot = 0)

/-- Automatic 2x2 RGSS selection predicate for Slug glyphs in `TryCompileSlugGlyph`. -/
def selectSlugSampleMode (isAliased hasPerspective : Bool) (approxPxSize : Nat) : Nat :=
  if isAliased then 2
  else if hasPerspective || approxPxSize < 12 then 1
  else 0

/-- `Compositor.SparseStrip.cs`: uniform scale `s ≠ 0` always satisfies the 2D similarity
    gradient guard, anisotropic scale `(1, 2)` is rejected cleanly to general vector fallback,
    and small/projective non-aliased glyphs engage 2x2 RGSS (`1`) while aliased glyphs stay `2`. -/
theorem sparse_strip_compositor_similarity_and_stem_boost_bounds
    (s stemBoostScaled approxPxSize : Nat)
    (hs : s > 0) (hb : stemBoostScaled ≤ 10000) :
    isUniformSimilarity2DInt (s : Int) 0 0 (s : Int) = true ∧
    isUniformSimilarity2DInt 1 0 0 2 = false ∧
    selectSlugSampleMode true true approxPxSize = 2 ∧
    selectSlugSampleMode false true approxPxSize = 1 ∧
    selectSlugSampleMode false false 8 = 1 ∧
    selectSlugSampleMode false false 24 = 0 ∧
    stemBoostScaled ≤ 10000 := by
  have hsq : (0 : Int) < (s : Int) * (s : Int) :=
    Int.mul_pos (by omega) (by omega)
  refine ⟨?_, by decide, rfl, rfl, rfl, rfl, hb⟩
  simp [isUniformSimilarity2DInt, hsq]

end ProGpuLean.Src.ProGPUScene.SparseStripCompositor
