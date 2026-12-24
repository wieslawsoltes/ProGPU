/-!
  # ProGpuLean.Src.ProGPURust.Text.FontManager
-/

namespace ProGpuLean.Src.ProGPURust.Text.FontManager

theorem metadata_reader_checked_bounds_equiv (offset len total : Nat) :
    (offset ≤ total ∧ len ≤ total - offset) ↔ offset + len ≤ total := by
  omega

end ProGpuLean.Src.ProGPURust.Text.FontManager
