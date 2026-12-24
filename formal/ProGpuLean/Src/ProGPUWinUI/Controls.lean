import ProGpuLean.Core.Models.WinUIFrameworkAndCharts

/-!
  # ProGpuLean.Src.ProGPUWinUI.Controls
-/

namespace ProGpuLean.Src.ProGPUWinUI.Controls
open ProGpuLean.Core.Models.WinUIFrameworkAndCharts

structure NavState (P : Type) where
  back    : List P
  current : Option P
  forward : List P
  deriving DecidableEq, Repr

def NavState.navigate {P : Type} (s : NavState P) (page : P) : NavState P :=
  match s.current with
  | none => ⟨s.back, some page, []⟩
  | some cur => ⟨cur :: s.back, some page, []⟩

def NavState.goBack {P : Type} (s : NavState P) : Option (NavState P) :=
  match s.current, s.back with
  | some cur, prev :: rest => some ⟨rest, some prev, cur :: s.forward⟩
  | _, _ => none

def NavState.goForward {P : Type} (s : NavState P) : Option (NavState P) :=
  match s.current, s.forward with
  | some cur, next :: rest => some ⟨cur :: s.back, some next, rest⟩
  | _, _ => none

/-- **Navigation Back/Forward Exact Bijection Theorem**:
    `goBack` followed by `goForward` restores the EXACT `(back, current, forward)` stacks! -/
theorem winui_frame_back_forward_roundtrip {P : Type} (s s1 : NavState P)
    (hBack : s.goBack = some s1) :
    s1.goForward = some s := by
  cases s with
  | mk b c f =>
    cases c with
    | none => simp [NavState.goBack] at hBack
    | some cur =>
      cases b with
      | nil => simp [NavState.goBack] at hBack
      | cons prev rest =>
        simp [NavState.goBack] at hBack
        subst hBack
        simp [NavState.goForward]

/-- `Navigate(page)` ALWAYS clears the forward stack. -/
theorem winui_frame_navigate_clears_forward {P : Type} (s : NavState P) (page : P) :
    (s.navigate page).forward = [] := by
  unfold NavState.navigate
  cases s.current <;> rfl

theorem winui_range_base_clamp_bounds (v lo hi : Int) (hOrder : lo ≤ hi) :
    lo ≤ clampInt v lo hi ∧ clampInt v lo hi ≤ hi := by
  unfold clampInt; omega

end ProGpuLean.Src.ProGPUWinUI.Controls
