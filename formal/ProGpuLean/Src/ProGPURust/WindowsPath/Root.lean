/-!
  # ProGpuLean.Src.ProGPURust.WindowsPath.Root
-/

namespace ProGpuLean.Src.ProGPURust.WindowsPath.Root

-- ============================================================================
-- 3. `src/ProGPU.Rust/windows-path`: Win32 length & `_dupenv_s` bounds safety
-- ============================================================================
def win32I32Max : Nat := 2147483647

def win32Length (len : Nat) : Option Nat :=
  if len ≤ win32I32Max then some len else none

theorem win32_length_ok_iff (len : Nat) :
    (win32Length len).isSome ↔ len ≤ win32I32Max := by
  unfold win32Length
  split <;> simp_all

/-- `_dupenv_s` NUL-stripped slice length (`windows-path/src/lib.rs:212-220`). -/
def dupenvSliceLen (status : Int) (isNull : Bool) (rawLen maxIsize : Nat) : Option Nat :=
  if status != 0 || isNull || rawLen < 2 then none
  else if rawLen > maxIsize then none
  else some (rawLen - 1)

theorem dupenv_slice_nonempty_and_bounded
    (status : Int) (isNull : Bool) (rawLen maxIsize sliceLen : Nat)
    (h : dupenvSliceLen status isNull rawLen maxIsize = some sliceLen) :
    1 ≤ sliceLen ∧ sliceLen < rawLen ∧ sliceLen < maxIsize := by
  unfold dupenvSliceLen at h
  split at h
  · contradiction
  · split at h
    · contradiction
    · injection h with heq
      subst heq
      rename_i h1 h2
      simp only [Bool.or_eq_true, decide_eq_true_eq, not_or] at h1
      omega

end ProGpuLean.Src.ProGPURust.WindowsPath.Root
