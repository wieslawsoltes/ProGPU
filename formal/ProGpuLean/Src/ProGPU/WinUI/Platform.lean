/-!
  # ProGpuLean.Src.ProGPU.WinUI.Platform
-/

namespace ProGpuLean.WinUI.Platform

def notifyRectChanging (found : Bool) (handlerAllow : Bool) : Bool × Bool :=
  if found then (true, handlerAllow) else (false, true)

theorem nonclient_registration_miss_preserves_defaults (handlerAllow : Bool) :
    notifyRectChanging false handlerAllow = (false, true) := by
  rfl

end ProGpuLean.WinUI.Platform
