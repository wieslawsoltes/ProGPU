/-!
  # ProGpuLean.Src.ProGPUMedia.Playback
-/

namespace ProGpuLean.Src.ProGPUMedia.Playback

def cueActive (start dur pos : Nat) : Bool :=
  decide (0 < dur) && decide (start ≤ pos) && decide (pos < start + dur)

theorem timed_cue_half_open_and_bsearch_halves (start pos low high : Nat) (hlt : low < high) :
    cueActive start 0 pos = false ∧
    let mid := low + (high - low) / 2
    low ≤ mid ∧ mid < high ∧ mid - low < high - low := by
  unfold cueActive
  simp
  omega

end ProGpuLean.Src.ProGPUMedia.Playback
