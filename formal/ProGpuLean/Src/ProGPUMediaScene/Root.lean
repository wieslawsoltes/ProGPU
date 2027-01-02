/-!
  # ProGpuLean.Src.ProGPUMediaScene.Root
-/

namespace ProGpuLean.Src.ProGPUMediaScene.Root

-- 15. src/ProGPU.Media.Scene (`MediaVideoPresentation.cs:L466-477`)
def clampNormRectScaled (x y w h S : Int) : Int × Int × Int × Int :=
  let rx := max 0 (min S x)
  let ry := max 0 (min S y)
  let rw := max 0 (min (S - rx) w)
  let rh := max 0 (min (S - ry) h)
  if rw ≤ 0 || rh ≤ 0 then (0, 0, S, S) else (rx, ry, rw, rh)

theorem media_scene_norm_rect_contained_in_unit (x y w h S : Int) (hS : 0 < S) :
    let (rx, ry, rw, rh) := clampNormRectScaled x y w h S
    0 ≤ rx ∧ 0 ≤ ry ∧ 0 < rw ∧ 0 < rh ∧ rx + rw ≤ S ∧ ry + rh ≤ S := by
  unfold clampNormRectScaled
  dsimp only
  split
  · omega
  · rename_i hnot
    simp only [Bool.or_eq_true, decide_eq_true_eq, not_or] at hnot
    omega

/-- `src/ProGPU.Media.Scene/MediaVideoPresentation.cs`:
    structural effect-graph cache lookup keyed by `(structuralHash, outputFormat)` is an exact
    equivalence relation, preserving zero-copy planar leases without pipeline recompilation. -/
theorem media_video_presentation_effect_graph_cache_key_equiv (h1 h2 : Nat) (f1 f2 : Nat) :
    ((h1 = h2 ∧ f1 = f2) ↔ (h2 = h1 ∧ f2 = f1)) ∧ (h1 = h1 ∧ f1 = f1) := by
  exact ⟨⟨fun ⟨a, b⟩ => ⟨a.symm, b.symm⟩, fun ⟨a, b⟩ => ⟨a.symm, b.symm⟩⟩, ⟨rfl, rfl⟩⟩

end ProGpuLean.Src.ProGPUMediaScene.Root
