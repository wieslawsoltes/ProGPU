/-!
  # ProGpuLean.Src.ProGPUAndroidMedia.Shaders
-/

namespace ProGpuLean.Src.ProGPUAndroidMedia.Shaders

def androidFragOut (r0 r1 r2 r3 g0 g1 g2 g3 b0 b1 b2 b3 r g b a : Int) : Int × Int × Int × Int :=
  (r0 * r + r1 * g + r2 * b + r3,
   g0 * r + g1 * g + g2 * b + g3,
   b0 * r + b1 * g + b2 * b + b3,
   a)

theorem android_media_fragment_preserves_alpha_and_identity (r0 r1 r2 r3 g0 g1 g2 g3 b0 b1 b2 b3 r g b a : Int) :
    (androidFragOut r0 r1 r2 r3 g0 g1 g2 g3 b0 b1 b2 b3 r g b a).2.2.2 = a ∧
    androidFragOut 1 0 0 0 0 1 0 0 0 0 1 0 r g b a = (r, g, b, a) := by
  simp [androidFragOut]

end ProGpuLean.Src.ProGPUAndroidMedia.Shaders
