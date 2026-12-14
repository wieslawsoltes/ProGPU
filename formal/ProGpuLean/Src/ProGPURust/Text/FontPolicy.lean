/-!
  # ProGpuLean.Src.ProGPURust.Text.FontPolicy
-/

namespace ProGpuLean.Src.ProGPURust.Text.FontPolicy

def UNHINTED_SCAN_MASK : Nat := 7 ||| 0x200 ||| (0x38 <<< 16)

theorem unhinted_scan_mask_preserves_guard_bit_0x100 :
    UNHINTED_SCAN_MASK = 0x00380207 ∧ (UNHINTED_SCAN_MASK &&& 0x100) = 0 := by
  decide

end ProGpuLean.Src.ProGPURust.Text.FontPolicy
