/-!
  # ProGpuLean.Src.ProGPU.SamplesIOS
-/

namespace ProGpuLean.DirectManaged

-- 25. src/ProGPU.Samples.iOS (`ProGPU.Samples.iOS.csproj:L4-20`)
def iosUseInterpreter (isDebug isSimulator : Bool) : Bool :=
  isDebug || isSimulator

theorem samples_ios_release_device_is_pure_aot :
    iosUseInterpreter false false = false ∧
    iosUseInterpreter true false = true ∧
    iosUseInterpreter false true = true := by
  decide

end ProGpuLean.DirectManaged
