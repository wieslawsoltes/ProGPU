/-!
  # ProGpuLean.Src.ProGPULinuxMedia.Root
-/

namespace ProGpuLean.Src.ProGPULinuxMedia.Root

-- 14. src/ProGPU.Linux.Media (`IsoBmffNalAccessUnitReader.cs:L16-74`)
def maxAccessUnitBytes : Nat := 256 * 1024 * 1024

theorem linux_media_annexb_expansion_bounded (nalLenSize nalLen : Nat)
    (hsize : 1 ≤ nalLenSize ∧ nalLenSize ≤ 4) (hnal : 1 ≤ nalLen) :
    4 + nalLen ≤ 4 * (nalLenSize + nalLen) := by
  omega

theorem linux_media_largest_sample_quarter_cap (largestSample : Nat)
    (h : largestSample ≤ maxAccessUnitBytes / 4) :
    largestSample * 4 ≤ maxAccessUnitBytes := by
  unfold maxAccessUnitBytes at *
  omega

/-- `src/ProGPU.Linux.Media/LinuxV4l2ComputeEncoderSessionFactory.cs` & `LinuxV4l2PreciseMediaCompositionExportProvider.cs`:
    V4L2 compute hardware export requires even positive dimensions, and legacy V4L2 export
    fails closed whenever `hasComputeGraph = true`. -/
theorem linux_v4l2_compute_encoder_even_dims_and_fail_closed_guard
    (w h : Nat) (isLinux hasEnc hasGpu hasComputeGraph legacyBaseOk : Bool) :
    let computeOk := isLinux && hasEnc && hasGpu && hasComputeGraph &&
      decide (0 < w) && decide (0 < h) && decide (w % 2 = 0) && decide (h % 2 = 0)
    let legacyOk := legacyBaseOk && !hasComputeGraph
    (computeOk = true → w % 2 = 0 ∧ h % 2 = 0 ∧ 0 < w ∧ 0 < h) ∧
    (hasComputeGraph = true → legacyOk = false) := by
  constructor
  · intro hc
    simp only [Bool.and_eq_true, decide_eq_true_eq] at hc
    omega
  · intro hg
    simp [hg]

end ProGpuLean.Src.ProGPULinuxMedia.Root
