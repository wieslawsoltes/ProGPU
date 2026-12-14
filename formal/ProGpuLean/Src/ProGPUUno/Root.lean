/-!
  # ProGpuLean.Src.ProGPUUno.Root
-/

namespace ProGpuLean.Src.ProGPUUno.Root

-- 28. src/ProGPU.Uno (`ProGpuHostControl.cs:L181-188`)
def unoStagingPitch (width : Nat) : Nat := ((width * 4 + 255) / 256) * 256

theorem uno_staging_pitch_aligned_and_covers (width height : Nat) :
    256 ∣ unoStagingPitch width ∧
    width * 4 ≤ unoStagingPitch width ∧
    width * 4 * height ≤ unoStagingPitch width * height := by
  unfold unoStagingPitch
  have hge : width * 4 ≤ (width * 4 + 255) / 256 * 256 := by omega
  exact ⟨⟨(width * 4 + 255) / 256, by omega⟩, hge, Nat.mul_le_mul_right height hge⟩

end ProGpuLean.Src.ProGPUUno.Root
