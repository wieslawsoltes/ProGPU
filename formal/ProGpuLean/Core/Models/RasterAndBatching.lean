/-!
  # ProGpuLean.Core.Models.RasterAndBatching
-/

namespace ProGpuLean.Core.Models.RasterAndBatching

/-- Exact integer/ring 2D row-vector affine matrix `[m11, m12, m21, m22, m31, m32]`. -/
structure Affine2D where
  m11 : Int
  m12 : Int
  m21 : Int
  m22 : Int
  m31 : Int
  m32 : Int
  deriving Repr, DecidableEq

def Affine2D.mul (a b : Affine2D) : Affine2D :=
  { m11 := a.m11 * b.m11 + a.m12 * b.m21
    m12 := a.m11 * b.m12 + a.m12 * b.m22
    m21 := a.m21 * b.m11 + a.m22 * b.m21
    m22 := a.m21 * b.m12 + a.m22 * b.m22
    m31 := a.m31 * b.m11 + a.m32 * b.m21 + b.m31
    m32 := a.m31 * b.m12 + a.m32 * b.m22 + b.m32 }

def Affine2D.apply (m : Affine2D) (x y : Int) : Int × Int :=
  (x * m.m11 + y * m.m21 + m.m31, x * m.m12 + y * m.m22 + m.m32)

structure ScissorRect where
  x : Nat
  y : Nat
  w : Nat
  h : Nat
  deriving Repr, DecidableEq

/-- Exact mirror of `NativeScissor::intersection` (`scissor.rs`, using unbounded `Nat` / `u64`
    to guarantee zero 32-bit coordinate overflow). -/
def ScissorRect.intersect (a b : ScissorRect) : ScissorRect :=
  let x1 := max a.x b.x
  let y1 := max a.y b.y
  let x2 := min (a.x + a.w) (b.x + b.w)
  let y2 := min (a.y + a.h) (b.y + b.h)
  { x := x1, y := y1, w := x2 - x1, h := y2 - y1 }

structure Aabb where
  minX : Int
  minY : Int
  maxX : Int
  maxY : Int
  deriving Repr, DecidableEq

def Aabb.union (a b : Aabb) : Aabb :=
  { minX := min a.minX b.minX, minY := min a.minY b.minY
    maxX := max a.maxX b.maxX, maxY := max a.maxY b.maxY }

def Aabb.containsPoint (b : Aabb) (px py : Int) : Bool :=
  decide (b.minX ≤ px) && decide (px ≤ b.maxX) &&
  decide (b.minY ≤ py) && decide (py ≤ b.maxY)

end ProGpuLean.Core.Models.RasterAndBatching
