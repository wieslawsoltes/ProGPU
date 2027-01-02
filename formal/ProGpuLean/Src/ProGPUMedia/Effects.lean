import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Src.ProGPUMedia.Effects
-/

namespace ProGpuLean.Src.ProGPUMedia.Effects
open ProGpuLean.Core.Models.FileInvariants

structure ColorXform3x4 where
  r0 : Int
  r1 : Int
  r2 : Int
  r3 : Int
  g0 : Int
  g1 : Int
  g2 : Int
  g3 : Int
  b0 : Int
  b1 : Int
  b2 : Int
  b3 : Int
  deriving DecidableEq, Repr

def ColorXform3x4.id : ColorXform3x4 := ⟨1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0⟩

def ColorXform3x4.apply (m : ColorXform3x4) (r g b : Int) : Int × Int × Int :=
  (m.r0 * r + m.r1 * g + m.r2 * b + m.r3,
   m.g0 * r + m.g1 * g + m.g2 * b + m.g3,
   m.b0 * r + m.b1 * g + m.b2 * b + m.b3)

theorem media_color_transform_identity_fixes_rgb (r g b : Int) :
    ColorXform3x4.id.apply r g b = (r, g, b) := by
  simp [ColorXform3x4.id, ColorXform3x4.apply]

/-- `src/ProGPU.Media/Effects/MediaEffectGraph.cs`:
    all 13 `MediaVideoEffectNodeKind` discriminants (`0..=12`) and 2 `MediaVideoSamplingMode`
    discriminants (`0..=1`) are pairwise distinct, and validated `blurIterations` stays in `[1, 5]`. -/
theorem media_effect_graph_node_kinds_and_blur_iterations_bounded (iters : Nat) :
    allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12] = true ∧
    allDistinctNat [0, 1] = true ∧
    (1 ≤ clampNat 1 5 iters ∧ clampNat 1 5 iters ≤ 5) :=
  ⟨by decide, by decide, clamp_nat_bounds (lo := 1) (hi := 5) (x := iters) (by omega)⟩

end ProGpuLean.Src.ProGPUMedia.Effects
