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

/-- Direct2D 1.1 command list lifecycle (`progpu_native_direct2d_1_1.cpp:portable_command_list`):
    appending is admitted only while open, streaming is admitted only after close,
    and closing an already-closed command list fails closed. -/
def d2dCommandListCanAppend (isClosed : Bool) : Bool := !isClosed
def d2dCommandListCanStream (isClosed : Bool) : Bool := isClosed
def d2dCommandListClose (isClosed : Bool) : Option Bool :=
  if isClosed then none else some true

theorem d2d11_command_list_close_and_stream_sound :
    d2dCommandListCanAppend false = true ∧
    d2dCommandListCanStream false = false ∧
    d2dCommandListClose false = some true ∧
    d2dCommandListCanAppend true = false ∧
    d2dCommandListCanStream true = true ∧
    d2dCommandListClose true = none := by
  decide

/-- Direct2D vertical underline/strikethrough box orientation (`progpu_native_direct2d_render_target.cpp:draw_decoration`):
    vertical reading directions (2=TTB, 3=BTT) emit width=thickness and height=span,
    while horizontal reading directions (0=LTR, 1=RTL) emit width=span and height=thickness. -/
def d2dDecorationExtents (readingDir span thickness : Nat) : Nat × Nat :=
  if readingDir == 2 || readingDir == 3 then (thickness, span) else (span, thickness)

theorem d2d11_vertical_decoration_orientation_sound (span thickness : Nat) :
    d2dDecorationExtents 0 span thickness = (span, thickness) ∧
    d2dDecorationExtents 1 span thickness = (span, thickness) ∧
    d2dDecorationExtents 2 span thickness = (thickness, span) ∧
    d2dDecorationExtents 3 span thickness = (thickness, span) := by
  simp [d2dDecorationExtents]

end ProGpuLean.Src.ProGPUNative.Direct2D.Root
