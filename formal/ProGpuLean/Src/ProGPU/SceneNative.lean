import ProGpuLean.Core.Models.SceneGraphAndCompositor

/-!
  # ProGpuLean.Src.ProGPU.SceneNative
-/

namespace ProGpuLean.Scene

def ByteSpan.fits (s : ByteSpan) (total : Nat) : Prop :=
  s.offset + s.size ≤ total

/-- Arena sub-slice `[subOff, subOff + subLen)` fits inside the total stream if it fits inside `arena`. -/
theorem scene_arena_slice_in_bounds (arena : ByteSpan) (total subOff subLen : Nat)
    (hArena : arena.fits total) (hSub : subOff + subLen ≤ arena.size) :
    arena.offset + subOff + subLen ≤ total := by
  unfold ByteSpan.fits at hArena
  omega

end ProGpuLean.Scene
