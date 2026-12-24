/-!
  # ProGpuLean.Src.ProGPURust.FreeType.Root.Freetype
-/

namespace ProGpuLean.Src.ProGPURust.FreeType.Root.Freetype

-- 8. src/ProGPU.Rust/freetype/src (`lib.rs:L52-63`)
def ftCommonFlags : Nat := (1 <<< 3) ||| (1 <<< 15) ||| (1 <<< 7)

def ftVariantFlags : List Nat :=
  [ftCommonFlags, ftCommonFlags ||| (2 <<< 16), ftCommonFlags ||| (3 <<< 16), ftCommonFlags ||| (1 <<< 1)]

theorem rust_freetype_load_flags_injective_and_contains_common :
    ftCommonFlags = 32904 ∧
    ftVariantFlags.length = 4 ∧
    ftVariantFlags.Pairwise (· ≠ ·) ∧
    ftVariantFlags.all (fun f => (f &&& ftCommonFlags) == ftCommonFlags) = true := by
  decide

end ProGpuLean.Src.ProGPURust.FreeType.Root.Freetype
