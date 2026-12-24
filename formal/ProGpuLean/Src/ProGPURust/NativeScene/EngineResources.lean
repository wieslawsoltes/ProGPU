/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.EngineResources
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.EngineResources

def shelfPlace (x y row w h size : Nat) : Option (Nat × Nat × Nat × Nat) :=
  if w + 4 > size then none
  else if x + w + 2 ≤ size then
    if y + h + 2 ≤ size then some (x, y, x + w + 2, max row h) else none
  else
    let ny := y + row + 2
    if ny + h + 2 ≤ size then some (2, ny, 2 + w + 2, h) else none

theorem shelf_atlas_place_bounds_and_border (x y row w h size px py nx nrow : Nat)
    (hx : 2 ≤ x) (hy : 2 ≤ y) (_hsz : size ≤ 4096)
    (hres : shelfPlace x y row w h size = some (px, py, nx, nrow)) :
    2 ≤ px ∧ 2 ≤ py ∧ px + w + 2 ≤ size ∧ py + h + 2 ≤ size ∧ nx = px + w + 2 ∧ h ≤ nrow := by
  unfold shelfPlace at hres
  split at hres
  · cases hres
  · split at hres
    · split at hres
      · cases hres; refine ⟨hx, hy, by omega, by omega, rfl, Nat.le_max_right _ _⟩
      · cases hres
    · dsimp at hres
      split at hres
      · cases hres; refine ⟨by omega, by omega, by omega, by omega, rfl, Nat.le_refl _⟩
      · cases hres

end ProGpuLean.Src.ProGPURust.NativeScene.EngineResources
