/-!
  # ProGpuLean.Src.ProGPUNative.Compression.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Compression.Root

def deflateMaxDistance : Nat := 32768

def adler32Modulus : Nat := 65521

def gzipMinSize : Nat := 18

/-- Zlib RFC 1950 header check (`CMF`, `FLG`): `CM=8`, `CINFO≤7`, `FDICT=0`, `(CMF*256 + FLG) % 31 = 0`. -/
def zlibHeaderValid (cmf flg : Nat) : Bool :=
  cmf < 256 && flg < 256 &&
  cmf % 16 == 8 && cmf / 16 ≤ 7 &&
  (flg / 32) % 2 == 0 &&
  (cmf * 256 + flg) % 31 == 0

theorem zlib_standard_headers_valid :
    zlibHeaderValid 0x78 0x9C = true ∧
    zlibHeaderValid 0x78 0x01 = true ∧
    zlibHeaderValid 0x78 0xBB = false ∧
    zlibHeaderValid 0x88 0x99 = false := by
  decide

/-- Adler-32 step keeps both accumulators strictly `< 65521`. -/
def adler32Step (s1 s2 byte : Nat) : Nat × Nat :=
  let s1' := (s1 + byte) % adler32Modulus
  let s2' := (s2 + s1') % adler32Modulus
  (s1', s2')

theorem adler32_step_in_bounds (s1 s2 byte : Nat) :
    let (a, b) := adler32Step s1 s2 byte
    a < adler32Modulus ∧ b < adler32Modulus := by
  unfold adler32Step adler32Modulus
  exact ⟨Nat.mod_lt _ (by decide), Nat.mod_lt _ (by decide)⟩

end ProGpuLean.Src.ProGPUNative.Compression.Root
