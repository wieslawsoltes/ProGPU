/-!
  # ProGpuLean.Src.ProGPURust.Font.NativeSubset
-/

namespace ProGpuLean.Src.ProGPURust.Font.NativeSubset

/-- OpenType SFNT `head.checkSumAdjustment` exact magic constant `0xB1B0AFBA = 2981146554`. -/
def SFNT_CHECKSUM_MAGIC : Nat := 2981146554

def U32_MOD             : Nat := 4294967296

def computeHeadCheckSumAdjustment (fontChecksum : Nat) : Nat :=
  (SFNT_CHECKSUM_MAGIC + U32_MOD - (fontChecksum % U32_MOD)) % U32_MOD

/-- **SFNT `head.checkSumAdjustment` Conservation Theorem**:
    Adding `computeHeadCheckSumAdjustment(fontSum)` (computed with `checkSumAdjustment` zeroed!)
    back into the font sum ALWAYS yields exact OpenType magic `0xB1B0AFBA (mod 2^32)`. -/
theorem sfnt_head_checksum_magic (fontSum : Nat) :
    (fontSum + computeHeadCheckSumAdjustment fontSum) % U32_MOD = SFNT_CHECKSUM_MAGIC := by
  unfold computeHeadCheckSumAdjustment SFNT_CHECKSUM_MAGIC U32_MOD
  omega

end ProGpuLean.Src.ProGPURust.Font.NativeSubset
