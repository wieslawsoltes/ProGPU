/-!
  # ProGpuLean.Src.ProGPUAndroid.Root
-/

namespace ProGpuLean.Src.ProGPUAndroid.Root

-- 1. src/ProGPU.Android (`AndroidScrollDeltaPolicy.cs:L14-36`)
def androidNormDensity (density : Int) : Int := if density ≤ 0 then 1 else density

def androidIsPrecise (dx dy : Int) : Bool := (dx != 0) || (dy != 0)

theorem android_scroll_density_pos_and_precise_iff (d dx dy : Int) :
    0 < androidNormDensity d ∧ (androidIsPrecise dx dy = true ↔ dx ≠ 0 ∨ dy ≠ 0) := by
  unfold androidNormDensity androidIsPrecise
  constructor
  · split <;> omega
  · simp

-- 2. src/ProGPU.Android (`buildTransitive/ProGPU.Android.targets` PROGPUANDROID004)
def isForbiddenVrooomApkLibrary (fileName : String) : Bool :=
  fileName == "vulkan.vrooom.so" || fileName == "libvulkan_vrooom.so"

/-- `PROGPUANDROID004`: rejects bundling `vulkan.vrooom.so` or `libvulkan_vrooom.so` inside
    `AndroidNativeLibrary` of an `untrusted_app` APK (SELinux `execmem` prohibition) while
    admitting Dawn, wgpu-native, and ProGPU native engine payloads. -/
theorem android_progpuandroid004_rejects_app_bundled_vrooom :
    isForbiddenVrooomApkLibrary "vulkan.vrooom.so" = true ∧
    isForbiddenVrooomApkLibrary "libvulkan_vrooom.so" = true ∧
    isForbiddenVrooomApkLibrary "libwebgpu_dawn.so" = false ∧
    isForbiddenVrooomApkLibrary "libwgpu_native.so" = false ∧
    isForbiddenVrooomApkLibrary "libprogpu_native_dawn.so" = false := by
  decide

end ProGpuLean.Src.ProGPUAndroid.Root
