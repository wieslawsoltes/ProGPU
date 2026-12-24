/-!
  # ProGpuLean.Src.ProGPUAvalonia.Root
-/

namespace ProGpuLean.Src.ProGPUAvalonia.Root

-- 4. src/ProGPU.Avalonia (`GpuSharingInterop.cs:L98-103`)
def ioSurfaceRowPitch (width : Nat) : Nat := ((width * 4 + 255) / 256) * 256

theorem avalonia_iosurface_pitch_256_aligned (width : Nat) :
    256 ∣ ioSurfaceRowPitch width ∧
    width * 4 ≤ ioSurfaceRowPitch width ∧
    ioSurfaceRowPitch width < width * 4 + 256 := by
  unfold ioSurfaceRowPitch
  refine ⟨⟨(width * 4 + 255) / 256, by omega⟩, by omega, by omega⟩

end ProGpuLean.Src.ProGPUAvalonia.Root
