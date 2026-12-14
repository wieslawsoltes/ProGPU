/-!
  # ProGpuLean.Src.ProGPUNative.Browser.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Browser.Root

-- 1. src/ProGPU.Native/browser (`progpu_native_browser_evidence.cpp:L146-148`)
def browserReadbackRowBytes (width : Nat) : Nat := ((width * 4 + 255) / 256) * 256

theorem native_browser_readback_row_256_aligned (width : Nat) :
    256 ∣ browserReadbackRowBytes width ∧
    width * 4 ≤ browserReadbackRowBytes width ∧
    browserReadbackRowBytes width < width * 4 + 256 := by
  unfold browserReadbackRowBytes
  exact ⟨⟨(width * 4 + 255) / 256, by omega⟩, by omega, by omega⟩

end ProGpuLean.Src.ProGPUNative.Browser.Root
