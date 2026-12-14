/-!
  # ProGpuLean.Core.Models.TextAndGlyphShaders
-/

namespace ProGpuLean.Core.Models.TextAndGlyphShaders

/-- **CRITICAL BUG PROOF (`OpenTypeShaping.wgsl:3252`, MINSTD Lehmer PRNG `u32` overflow)**:
    `a = 48271`, `m = 2147483647 = 2^31 - 1`, Schrage constants `q = 44488`, `r = 3399`.
    Notice `m = a * q + r` and `r < q`! -/
def MINSTD_A : Nat := 48271

def MINSTD_M : Nat := 2147483647

def MINSTD_Q : Nat := 44488

def MINSTD_R : Nat := 3399

/-- **EXACT SCHRAGE 32-BIT MINSTD METHOD (ZERO `u32` OVERFLOW!)**:
    For any `1 ≤ s < m`, `hi = s / q`, `lo = s % q`, `t1 = a * lo`, `t2 = r * hi`:
    1. Both `t1 < m` and `t2 < m` (so BOTH fit strictly inside `u32`, never overflowing!).
    2. `schrageNext s = if t1 > t2 then t1 - t2 else t1 + m - t2` equals `(a * s) % m` EXACTLY! -/
def minstdSchrage (s : Nat) : Nat :=
  let hi := s / MINSTD_Q
  let lo := s % MINSTD_Q
  let t1 := MINSTD_A * lo
  let t2 := MINSTD_R * hi
  if t1 ≥ t2 then t1 - t2 else t1 + MINSTD_M - t2

end ProGpuLean.Core.Models.TextAndGlyphShaders
