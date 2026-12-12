/-!
  # ProGpuLean.Src.ProGPU.FontsNoto
-/

namespace ProGpuLean.DirectManaged

-- 13. src/ProGPU.Fonts.Noto (`NotoFontFamily.cs:L32-43`)
def notoFallbackOrder : List String := ["Noto Sans Symbols 2", "Noto Sans CJK JP"]

theorem fonts_noto_symbols_precedes_cjk :
    notoFallbackOrder.length = 2 ∧
    notoFallbackOrder.head? = some "Noto Sans Symbols 2" ∧
    notoFallbackOrder.Pairwise (· ≠ ·) := by
  decide

end ProGpuLean.DirectManaged
