/-!
  # ProGpuLean.Src.ProGPUMedia.Effects
-/

namespace ProGpuLean.Src.ProGPUMedia.Effects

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

end ProGpuLean.Src.ProGPUMedia.Effects
