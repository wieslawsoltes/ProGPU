import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples.Browser :: `wwwroot` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPU.Samples.Browser.WwwrootP10Files

/-- `src/ProGPU.Samples.Browser/wwwroot/main.js` (L153-L168): main.js: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem wwwroot_main_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

end ProGpuLean.Src.ProGPU.Samples.Browser.WwwrootP10Files
