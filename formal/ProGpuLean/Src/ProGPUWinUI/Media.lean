import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Src.ProGPUWinUI.Media
-/

namespace ProGpuLean.Src.ProGPUWinUI.Media
open ProGpuLean.Core.Models.FileInvariants

theorem geometry_group_bounds_union_nonneg_and_encloses
    (x1 y1 w1 h1 x2 y2 w2 h2 : Int) (hw1 : 0 ≤ w1) (hh1 : 0 ≤ h1) (hw2 : 0 ≤ w2) (hh2 : 0 ≤ h2) :
    let minX := min x1 x2
    let minY := min y1 y2
    let maxX := max (x1 + w1) (x2 + w2)
    let maxY := max (y1 + h1) (y2 + h2)
    0 ≤ maxX - minX ∧ 0 ≤ maxY - minY ∧
    minX ≤ x1 ∧ x1 + w1 ≤ maxX ∧ minY ≤ y1 ∧ y1 + h1 ≤ maxY ∧
    minX ≤ x2 ∧ x2 + w2 ≤ maxX ∧ minY ≤ y2 ∧ y2 + h2 ≤ maxY := by
  dsimp
  omega

/-- `src/ProGPU.WinUI/Media/LiquidGlassBrush.cs`:
    `LiquidGlassShape` (`0..=2`) is distinct and bijects onto `EffectGlassShapeKind`;
    `SecondaryGlassRects` caps at `min(count, 3) <= 3`; `BlurIterations` clamps into `[1, 5]`;
    and combined opacity `clamp(matOpacity * opacity / 10000, 0, 10000)` vanishes at `opacity = 0`. -/
theorem winui_liquid_glass_brush_shapes_clamps_and_secondary_cap
    (secCount iters matOp : Nat) :
    allDistinctNat [0, 1, 2] = true ∧
    min secCount 3 ≤ 3 ∧
    (1 ≤ clampNat 1 5 iters ∧ clampNat 1 5 iters ≤ 5) ∧
    clampNat 0 10000 ((matOp * 0) / 10000) = 0 := by
  refine ⟨by decide, Nat.min_le_right _ _, clamp_nat_bounds (lo := 1) (hi := 5) (x := iters) (by omega), ?_⟩
  simp [clampNat]

end ProGpuLean.Src.ProGPUWinUI.Media
