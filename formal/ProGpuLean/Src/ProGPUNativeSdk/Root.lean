/-!
  # ProGpuLean.Src.ProGPUNativeSdk.Root
-/

namespace ProGpuLean.Src.ProGPUNativeSdk.Root

-- 18. src/ProGPU.Native.Sdk (`ProGPU.Native.Sdk.csproj:L3-11`)
structure NativeSdkPackPolicy where
  isPackable : Bool
  includeBuildOutput : Bool
  suppressDepsWhenPacking : Bool
  excludesDynamicLibs : Bool
  deriving Repr, DecidableEq

def nativeSdkPolicy : NativeSdkPackPolicy := ⟨true, false, true, true⟩

theorem native_sdk_archive_only_policy :
    nativeSdkPolicy.isPackable = true ∧
    nativeSdkPolicy.includeBuildOutput = false ∧
    nativeSdkPolicy.excludesDynamicLibs = true := by
  decide

end ProGpuLean.Src.ProGPUNativeSdk.Root
