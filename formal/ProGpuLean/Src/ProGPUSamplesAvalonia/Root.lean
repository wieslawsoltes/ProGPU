/-!
  # ProGpuLean.Src.ProGPUSamplesAvalonia.Root
-/

namespace ProGpuLean.Src.ProGPUSamplesAvalonia.Root

-- 21. src/ProGPU.Samples.Avalonia (`AvaloniaSampleBenchmark.cs:L603-635`)
def percentileBounds (count lower : Nat) : Nat × Nat :=
  (lower, min (count - 1) (lower + 1))

theorem samples_avalonia_percentile_indices_valid (count lower : Nat)
    (hcnt : 0 < count) (hlo : lower < count) :
    let (lo, hi) := percentileBounds count lower
    lo ≤ hi ∧ hi < count := by
  unfold percentileBounds
  dsimp only
  omega

end ProGpuLean.Src.ProGPUSamplesAvalonia.Root
