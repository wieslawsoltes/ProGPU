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

/-- `src/ProGPU.Native/browser/Bridge/progpu_native_browser_bridge.h`:
    PGPU opcode 75 external video color-space enum (`SRGB=0, DISPLAY_P3=1`) and option bitmasks
    (`FLIP_Y=1<<8, ALLOW_COPY_FALLBACK=1<<9, REQUIRE_ZERO_COPY=1<<10`) are strictly bit-disjoint. -/
theorem native_browser_bridge_external_video_flags_disjoint :
    (0 ≠ 1) ∧
    ((1 : Nat) &&& 256 = 0 ∧ (1 : Nat) &&& 512 = 0 ∧ (1 : Nat) &&& 1024 = 0) ∧
    ((256 : Nat) &&& 512 = 0 ∧ (256 : Nat) &&& 1024 = 0 ∧ (512 : Nat) &&& 1024 = 0) := by
  decide

end ProGpuLean.Src.ProGPUNative.Browser.Root
