/-!
  # ProGpuLean.Src.ProGPUSamplesIOS.Root
-/

namespace ProGpuLean.Src.ProGPUSamplesIOS.Root

-- 25. src/ProGPU.Samples.iOS (`ProGPU.Samples.iOS.csproj:L4-20`)
def iosUseInterpreter (isDebug isSimulator : Bool) : Bool :=
  isDebug || isSimulator

theorem samples_ios_release_device_is_pure_aot :
    iosUseInterpreter false false = false ∧
    iosUseInterpreter true false = true ∧
    iosUseInterpreter false true = true := by
  decide

end ProGpuLean.Src.ProGPUSamplesIOS.Root
