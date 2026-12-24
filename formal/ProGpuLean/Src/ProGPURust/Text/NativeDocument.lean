/-!
  # ProGpuLean.Src.ProGPURust.Text.NativeDocument
-/

namespace ProGpuLean.Src.ProGPURust.Text.NativeDocument

/-- Shared pagination line-bottom formula (`native_document/paginate.rs`):
    using the exact same `lineBottom` in both binary-search `fits()` and page emission
    guarantees `fits → emitSafe` with zero floating-point re-association mismatch! -/
def paginateLineBottom (leadingSpace deltaPrefix deltaSpaceBefore lineHeight : Int) : Int :=
  leadingSpace + deltaPrefix + deltaSpaceBefore + lineHeight

theorem paginate_fit_eq_emit (ls dp ds lh pageHeight : Int) :
    (paginateLineBottom ls dp ds lh ≤ pageHeight) ↔
      (ls + dp + ds + lh ≤ pageHeight) := by
  unfold paginateLineBottom
  rfl

def TOM_MIN_UNIT_COUNT : Int := -2147483648

def TOM_MAX_UNIT_COUNT : Int :=  2147483647

end ProGpuLean.Src.ProGPURust.Text.NativeDocument
