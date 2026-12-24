/-!
  # ProGpuLean.Src.ProGPUNative.Direct2D.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Direct2D.Root

/-- Direct2D typed scope stack (`Clip` vs `Layer`) rejects mismatched pop operations. -/
inductive D2dScope | clip | layer deriving DecidableEq, Repr

def d2dPop (expected : D2dScope) (stack : List D2dScope) : Option (List D2dScope) :=
  match stack with
  | top :: rest => if top == expected then some rest else none
  | [] => none

theorem d2d_scope_rejects_mismatch (rest : List D2dScope) :
    d2dPop .clip (.layer :: rest) = none ∧ d2dPop .layer (.clip :: rest) = none := by
  simp [d2dPop]

/-- Direct2D rectangle stroke path selection (`progpu_native_direct2d_compat.cpp:select_rectangle_stroke_path`):
    positive-width normal styles (solid or dashed) route through the path stroker;
    zero width or non-normal (`fixed`/`hairline`) styles are never selected and dashed fallbacks fail closed. -/
def d2dSelectRectangleStrokePath (hasStyle isPositiveWidth isNormalTransform : Bool) : Bool :=
  hasStyle && isPositiveWidth && isNormalTransform

def d2dRectangleBoundsAdmitted (hasStyle isDashed isPositiveWidth isNormalTransform : Bool) : Bool :=
  d2dSelectRectangleStrokePath hasStyle isPositiveWidth isNormalTransform || !isDashed

theorem d2d_rectangle_stroke_selection_sound (isDashed isPositiveWidth isNormalTransform : Bool) :
    d2dSelectRectangleStrokePath true true true = true ∧
    (d2dSelectRectangleStrokePath true isPositiveWidth isNormalTransform = false →
      isDashed = true →
      d2dRectangleBoundsAdmitted true isDashed isPositiveWidth isNormalTransform = false) := by
  refine ⟨rfl, ?_⟩
  intro hNotSel hDash
  simp [d2dRectangleBoundsAdmitted, hNotSel, hDash]

end ProGpuLean.Src.ProGPUNative.Direct2D.Root
