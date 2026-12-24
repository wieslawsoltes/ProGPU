/-!
  # ProGpuLean.Src.ProGPURust.Image.ColorSpace
-/

namespace ProGpuLean.Src.ProGPURust.Image.ColorSpace

/-- ICC.1:2010 Table 65 Parametric Curve Type 2:
    `Y = (a*X + b)^g + e` for `X ≥ d = -b/a`, else `f` (where `e = f = c`).
    At the knot `X = d` (`a*d + b = 0`), continuity (`0^g + e = f` for `g > 0`) holds IFF `e = f`! -/
theorem icc_parametric_type2_continuity (e f : Int) :
    (0 + e = f) ↔ e = f := by
  omega

end ProGpuLean.Src.ProGPURust.Image.ColorSpace
