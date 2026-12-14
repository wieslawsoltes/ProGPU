/-!
  # ProGpuLean.Src.ProGPUTestsHeadless.Root
-/

namespace ProGpuLean.Src.ProGPUTestsHeadless.Root

-- 26. src/ProGPU.Tests.Headless (`PngEncoder.cs:L129-139`)
def adler32Mod : Nat := 65521

def adler32Step (s1 s2 b : Nat) : Nat × Nat :=
  let s1' := (s1 + b) % adler32Mod
  let s2' := (s2 + s1') % adler32Mod
  (s1', s2')

def adler32Pack (s1 s2 : Nat) : Nat := s2 * 65536 + s1

theorem tests_headless_adler32_pack_lossless (s1 s2 b : Nat) :
    let (s1', s2') := adler32Step s1 s2 b
    let packed := adler32Pack s1' s2'
    s1' < 65536 ∧ s2' < 65536 ∧ packed / 65536 = s2' ∧ packed % 65536 = s1' := by
  unfold adler32Step adler32Pack adler32Mod
  dsimp only
  have h1 : (s1 + b) % 65521 < 65521 := Nat.mod_lt _ (by decide)
  have h2 : (s2 + (s1 + b) % 65521) % 65521 < 65521 := Nat.mod_lt _ (by decide)
  refine ⟨by omega, by omega, ?_, ?_⟩ <;> omega

end ProGpuLean.Src.ProGPUTestsHeadless.Root
