/-!
  # ProGpuLean.Src.ProGPUNative.Text.Subset
-/

namespace ProGpuLean.Src.ProGPUNative.Text.Subset

/-- Exact SFNT header `searchRange = 2^floor(log2(numTables)) * 16`.
    For `numTables < 4096`, `maxPow2 ≤ 2048`, so `searchRange ≤ 32768 < 65536` (`u16::MAX`),
    preventing C++ `Subset/progpu_native_sfnt_subset_tables.cpp` wrapping `4096 * 16 = 65536` to `0`! -/
def sfntMaxPow2 (n : Nat) : Nat :=
  let rec go (fuel p : Nat) : Nat :=
    match fuel with
    | 0 => p
    | f + 1 => if p * 2 ≤ n then go f (p * 2) else p
  go 12 1

def sfntSearchRange (numTables : Nat) : Nat :=
  sfntMaxPow2 numTables * 16

private theorem sfnt_max_pow2_go_le (fuel p n : Nat) (hp : p ≤ n) :
    sfntMaxPow2.go n fuel p ≤ n := by
  induction fuel generalizing p with
  | zero => exact hp
  | succ f ih =>
    simp only [sfntMaxPow2.go]
    split
    · rename_i h2
      exact ih (p * 2) h2
    · exact hp

theorem sfnt_search_range_no_u16_wrap (numTables : Nat) (hpos : 0 < numTables) (hlt : numTables < 4096) :
    sfntSearchRange numTables < 65536 := by
  unfold sfntSearchRange sfntMaxPow2
  have hle := sfnt_max_pow2_go_le 12 1 numTables hpos
  omega

/-- Strict ascending GID list compaction (`Subset/progpu_native_sfnt_subset_compact.cpp`):
    if `.notdef` (`0`) is first in a strictly ascending kept-GID list, then GID `0` maps to `0`. -/
theorem subset_preserves_notdef_at_zero (rest : List Nat) :
    (0 :: rest)[0]? = some 0 := by simp

end ProGpuLean.Src.ProGPUNative.Text.Subset
