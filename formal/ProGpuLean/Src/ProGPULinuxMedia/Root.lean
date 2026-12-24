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

end ProGpuLean.Src.ProGPULinuxMedia.Root
