/-!
  # ProGpuLean.Core.Models.AtlasPacking
-/

namespace ProGpuLean.Core.Models.AtlasPacking

structure AtlasRect where
  x : Nat
  y : Nat
  w : Nat
  h : Nat
  deriving Repr, DecidableEq

/-- Simple interior disjointness (`gutter = 0`). -/
def AtlasRect.Disjoint (a b : AtlasRect) : Prop :=
  a.x + a.w ≤ b.x ∨ b.x + b.w ≤ a.x ∨ a.y + a.h ≤ b.y ∨ b.y + b.h ≤ a.y

/-- Containment inside `[gutter, atlasSize - gutter]^2`. -/
def AtlasRect.WithinBounds (r : AtlasRect) (atlasSize gutter : Nat) : Prop :=
  gutter ≤ r.x ∧ gutter ≤ r.y ∧ r.x + r.w + gutter ≤ atlasSize ∧ r.y + r.h + gutter ≤ atlasSize

/-- Two rects are separated by at least `gutter` texels horizontally OR vertically (zero bleed!). -/
def AtlasRect.GutterDisjoint (a b : AtlasRect) (gutter : Nat) : Prop :=
  a.x + a.w + gutter ≤ b.x ∨ b.x + b.w + gutter ≤ a.x ∨
  a.y + a.h + gutter ≤ b.y ∨ b.y + b.h + gutter ≤ a.y

def AtlasRect.ContainedIn (sub sup : AtlasRect) : Prop :=
  sup.x ≤ sub.x ∧ sup.y ≤ sub.y ∧ sub.x + sub.w ≤ sup.x + sup.w ∧ sub.y + sub.h ≤ sup.y + sup.h

end ProGpuLean.Core.Models.AtlasPacking
