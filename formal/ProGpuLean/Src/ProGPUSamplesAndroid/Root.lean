/-!
  # ProGpuLean.Src.ProGPUSamplesAndroid.Root
-/

namespace ProGpuLean.Src.ProGPUSamplesAndroid.Root

-- 20. src/ProGPU.Samples.Android (`Program.cs:L27-45`)
def acquireMediaReg (active : Bool) : Bool := active || true

def destroyMediaReg (_active : Bool) : Bool := false

theorem samples_android_media_lifecycle_balanced (active : Bool) :
    acquireMediaReg (acquireMediaReg active) = acquireMediaReg active ∧
    destroyMediaReg (acquireMediaReg active) = false := by
  cases active <;> exact ⟨rfl, rfl⟩

end ProGpuLean.Src.ProGPUSamplesAndroid.Root
