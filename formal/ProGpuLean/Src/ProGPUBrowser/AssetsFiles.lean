import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Browser :: `BrowserAssets` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUBrowser.AssetsFiles

/-- `src/ProGPU.Browser/BrowserAssets/progpu-browser.js` (L153-L168): progpu-browser.js: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem browser_assets_progpu_browser_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- The scale `measurePhysicalCanvas` sizes the framebuffer with, in percent: never below 100,
    whatever `devicePixelRatio` is. -/
def framebufferScalePercent (devicePixelRatioPercent : Nat) : Nat := max 100 devicePixelRatioPercent

/-- `src/ProGPU.Browser/BrowserAssets/progpu-browser.js` (L355-L4074): `writeCanvasMetrics` reports the scale
    `resizeCanvas` sized the framebuffer with. The engine divides the framebuffer size by the reported scale,
    so it gets the CSS size back; reporting a `devicePixelRatio` below 1 (a zoomed-out page) instead would
    describe a framebuffer smaller than the real one. -/
theorem browser_assets_progpu_browser_canvas_metrics_report_framebuffer_scale
    (cssSize devicePixelRatioPercent : Nat) :
    100 ≤ framebufferScalePercent devicePixelRatioPercent ∧
    (cssSize * framebufferScalePercent devicePixelRatioPercent) /
      framebufferScalePercent devicePixelRatioPercent = cssSize ∧
    (0 < cssSize → devicePixelRatioPercent < 100 →
      cssSize * devicePixelRatioPercent < cssSize * framebufferScalePercent devicePixelRatioPercent) := by
  have hscale : 100 ≤ framebufferScalePercent devicePixelRatioPercent := by
    unfold framebufferScalePercent
    omega
  refine ⟨hscale, Nat.mul_div_cancel _ (by omega), ?_⟩
  intro hcss hzoomed
  exact (Nat.mul_lt_mul_left hcss).mpr (by omega)

end ProGpuLean.Src.ProGPUBrowser.AssetsFiles
