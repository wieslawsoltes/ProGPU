/-!
  # ProGpuLean.Core.Models.AtlasPacking
-/

namespace ProGpuLean.Text

structure AtlasRect where
  x : Nat
  y : Nat
  w : Nat
  h : Nat
  deriving Repr, DecidableEq

/-- Simple interior disjointness (`gutter = 0`). -/
def AtlasRect.Disjoint (a b : AtlasRect) : Prop :=
  a.x + a.w ≤ b.x ∨ b.x + b.w ≤ a.x ∨ a.y + a.h ≤ b.y ∨ b.y + b.h ≤ a.y

end ProGpuLean.Text
