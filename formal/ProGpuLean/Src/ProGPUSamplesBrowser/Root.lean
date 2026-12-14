/-!
  # ProGpuLean.Src.ProGPUSamplesBrowser.Root
-/

namespace ProGpuLean.Src.ProGPUSamplesBrowser.Root

-- 22. src/ProGPU.Samples.Browser (`progpu-audio-worklet-smoke.js:L11-44`)
def workletGain (configured : Int) (isFinite : Bool) : Int :=
  if isFinite then max 0 configured else 1

theorem samples_browser_worklet_gain_nonneg (g : Int) (fin : Bool) :
    0 ≤ workletGain g fin := by
  unfold workletGain
  cases fin <;> simp <;> omega

end ProGpuLean.Src.ProGPUSamplesBrowser.Root
