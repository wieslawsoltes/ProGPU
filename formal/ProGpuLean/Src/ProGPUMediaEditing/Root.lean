/-!
  # ProGpuLean.Src.ProGPUMediaEditing.Root
-/

namespace ProGpuLean.Src.ProGPUMediaEditing.Root

/-- Media clip trim & splice duration conservation (`ProGPU.Media.Editing`). -/
structure MediaClip where
  original  : Nat
  trimStart : Nat
  trimEnd   : Nat
  valid     : trimStart + trimEnd ≤ original

def MediaClip.trimmedDuration (c : MediaClip) : Nat := c.original - c.trimStart - c.trimEnd

def spliceDuration (clips : List MediaClip) : Nat :=
  clips.foldl (fun acc c => acc + c.trimmedDuration) 0

theorem media_clip_trim_conservation (c : MediaClip) :
    c.trimStart + c.trimmedDuration + c.trimEnd = c.original := by
  unfold MediaClip.trimmedDuration
  have := c.valid
  omega

theorem media_splice_append_additive (a b : List MediaClip) :
    spliceDuration (a ++ b) = spliceDuration a + spliceDuration b := by
  unfold spliceDuration
  have hGen : ∀ (xs : List MediaClip) (init : Nat),
      xs.foldl (fun acc c => acc + c.trimmedDuration) init =
      init + xs.foldl (fun acc c => acc + c.trimmedDuration) 0 := by
    intro xs
    induction xs with
    | nil => intro init; simp
    | cons x rest ih =>
        intro init
        simp only [List.foldl_cons, Nat.zero_add]
        rw [ih (init + x.trimmedDuration), ih x.trimmedDuration]
        omega
  rw [List.foldl_append, hGen b]

end ProGpuLean.Src.ProGPUMediaEditing.Root
