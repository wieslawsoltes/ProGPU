/-!
  # ProGpuLean.Src.ProGPUWinUI.Windows
-/

namespace ProGpuLean.Src.ProGPUWinUI.Windows

def scaleBuckets : List Nat :=
  [100, 120, 125, 140, 150, 160, 175, 180, 200, 225, 250, 300, 350, 400, 450, 500]

def snapScale (pct : Nat) : Nat :=
  scaleBuckets.foldl (fun best s =>
    let dBest := if best ≤ pct then pct - best else best - pct
    let dS := if s ≤ pct then pct - s else s - pct
    if dS < dBest then s else best) 100

theorem display_resolution_scale_bucket_table_valid :
    scaleBuckets.length = 16 ∧
    scaleBuckets.all (fun s => 100 ≤ s && s ≤ 500 && snapScale s == s) = true := by
  decide

end ProGpuLean.Src.ProGPUWinUI.Windows
