/-!
  # ProGpuLean.Src.ProGPUWinUI.System
-/

namespace ProGpuLean.Src.ProGPUWinUI.System

def normThemeState (hc : Bool) (scheme : String) : Bool × String :=
  if hc then (true, scheme) else (false, "")

def notifyChanged (oldS newS : Bool × String) : Bool := oldS != newS

theorem theme_settings_guard_and_notify_idempotent (scheme : String) (st : Bool × String) :
    (normThemeState false scheme).2 = "" ∧
    notifyChanged st st = false := by
  simp [normThemeState, notifyChanged]

end ProGpuLean.Src.ProGPUWinUI.System
