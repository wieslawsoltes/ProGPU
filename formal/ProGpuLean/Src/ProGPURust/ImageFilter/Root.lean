/-!
  # ProGpuLean.Src.ProGPURust.ImageFilter.Root
-/

namespace ProGpuLean.Src.ProGPURust.ImageFilter.Root

-- 13. src/ProGPU.Rust/src/image_filter (`parameters.rs:L10-35`)
def morphologyParamsValid (dx dy radius dilate : Nat) : Bool :=
  ((dx == 1 && dy == 0) || (dx == 0 && dy == 1)) && (radius ≤ 128) && (dilate ≤ 1)

theorem rust_image_filter_morphology_taps_bounded (dx dy radius dilate : Nat)
    (h : morphologyParamsValid dx dy radius dilate = true) :
    dx * dx + dy * dy = 1 ∧ 1 ≤ 2 * radius + 1 ∧ 2 * radius + 1 ≤ 257 := by
  unfold morphologyParamsValid at h
  simp only [Bool.and_eq_true, Bool.or_eq_true, beq_iff_eq, decide_eq_true_eq] at h
  rcases h with ⟨⟨hdir, hrad⟩, _⟩
  rcases hdir with ⟨rfl, rfl⟩ | ⟨rfl, rfl⟩ <;> omega

end ProGpuLean.Src.ProGPURust.ImageFilter.Root
