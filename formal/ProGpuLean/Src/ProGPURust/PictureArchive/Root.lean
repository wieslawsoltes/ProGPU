/-!
  # ProGpuLean.Src.ProGPURust.PictureArchive.Root
-/

namespace ProGpuLean.Src.ProGPURust.PictureArchive.Root

-- 16. src/ProGPU.Rust/src/picture_archive (`io.rs:L52-61`)
def encodeNullableCount (maxElems : Nat) (x : Option Nat) : Option Int :=
  match x with
  | none => some (-1)
  | some n => if n ≤ maxElems then some (Int.ofNat n) else none

def decodeNullableCount (maxElems : Nat) (raw : Int) : Option (Option Nat) :=
  if raw == -1 then some none
  else if 0 ≤ raw && raw ≤ Int.ofNat maxElems then some (some raw.toNat)
  else none

theorem rust_picture_archive_nullable_count_roundtrip (maxElems : Nat) (x : Option Nat) (raw : Int)
    (henc : encodeNullableCount maxElems x = some raw) :
    decodeNullableCount maxElems raw = some x := by
  cases x with
  | none =>
    simp [encodeNullableCount] at henc
    subst henc
    rfl
  | some n =>
    unfold encodeNullableCount at henc
    by_cases hle : n ≤ maxElems
    · simp only [hle, ↓reduceIte, Option.some.injEq] at henc
      subst henc
      unfold decodeNullableCount
      have hne : ((n : Int) == -1) = false := beq_false_of_ne (by omega)
      have hge : (0 : Int) ≤ (n : Int) := by omega
      have hle' : (n : Int) ≤ (maxElems : Int) := by omega
      simp [Int.ofNat_eq_coe, hne, hge, hle']
    · simp [hle] at henc

end ProGpuLean.Src.ProGPURust.PictureArchive.Root
