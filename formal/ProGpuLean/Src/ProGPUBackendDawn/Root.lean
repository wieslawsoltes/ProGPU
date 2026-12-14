/-!
  # ProGpuLean.Src.ProGPUBackendDawn.Root
-/

namespace ProGpuLean.Src.ProGPUBackendDawn.Root

/-- Dawn present mode selection (`DawnSurfacePresentModePolicy.cs`):
    always selects an element present in the non-empty `modes` inventory. -/
def selectPresentMode (vsync : Bool) (modes : List Nat) : Option Nat :=
  if !vsync && modes.contains 0 then some 0       -- Immediate = 0
  else if modes.contains 1 then some 1            -- Fifo = 1
  else modes.head?

theorem dawn_present_mode_in_inventory (vsync : Bool) (modes : List Nat) (m : Nat)
    (hSel : selectPresentMode vsync modes = some m) :
    modes.contains m = true := by
  unfold selectPresentMode at hSel
  split at hSel
  · rename_i h1
    cases hSel
    simp only [Bool.and_eq_true] at h1
    exact h1.2
  · split at hSel
    · rename_i h2; cases hSel; exact h2
    · cases modes with
      | nil => simp at hSel
      | cons x xs =>
          simp only [List.head?, Option.some.injEq] at hSel
          subst hSel
          simp [List.contains]

end ProGpuLean.Src.ProGPUBackendDawn.Root
