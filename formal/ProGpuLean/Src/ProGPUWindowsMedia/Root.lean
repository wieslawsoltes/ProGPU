/-!
  # ProGpuLean.Src.ProGPUWindowsMedia.Root
-/

namespace ProGpuLean.Src.ProGPUWindowsMedia.Root

-- 31. src/ProGPU.Windows.Media (`WindowsGpuVideoEffectPlan.cs:L13-52`)
def winMediaIsIdentity (colorIdentity : Bool) (blur : Nat) : Bool :=
  colorIdentity && (blur == 0)

def winMediaHasSpatial (blur : Nat) : Bool := decide (0 < blur)

theorem windows_media_effect_plan_identity_iff (colorId : Bool) (blur : Nat) :
    (winMediaIsIdentity colorId blur = true ↔ colorId = true ∧ blur = 0) ∧
    (winMediaHasSpatial blur = true ↔ 0 < blur) := by
  unfold winMediaIsIdentity winMediaHasSpatial
  simp

/-- `src/ProGPU.Windows.Media/WindowsMediaFoundationComputeEncoderSessionFactory.cs` & `WindowsMediaFoundationCompositionExportProvider.cs`:
    Windows DXGI/MF compute export requires even positive dimensions `<= 16384` and D3D12 Dawn,
    while legacy MF export fails closed whenever `hasComputeGraph = true`. -/
theorem windows_mf_compute_encoder_even_dims_and_fail_closed_guard
    (w h : Nat) (isWin hasDawn hasComputeGraph legacyBaseOk : Bool) :
    let computeOk := isWin && hasDawn && hasComputeGraph &&
      decide (0 < w) && decide (w ≤ 16384) && decide (0 < h) && decide (h ≤ 16384) &&
      decide (w % 2 = 0) && decide (h % 2 = 0)
    let legacyOk := legacyBaseOk && !hasComputeGraph
    (computeOk = true → w % 2 = 0 ∧ h % 2 = 0 ∧ w ≤ 16384 ∧ h ≤ 16384) ∧
    (hasComputeGraph = true → legacyOk = false) := by
  constructor
  · intro hc
    simp only [Bool.and_eq_true, decide_eq_true_eq] at hc
    omega
  · intro hg
    simp [hg]

end ProGpuLean.Src.ProGPUWindowsMedia.Root
