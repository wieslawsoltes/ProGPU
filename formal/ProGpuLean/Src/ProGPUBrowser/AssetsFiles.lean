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

/-- What `reloadAfterDeviceLoss` does with a lost device. -/
inductive DeviceLossAction where
  | reload
  | lostAgain
  | notRestored
  deriving DecidableEq

/-- The decision of `reloadAfterDeviceLoss`. `last` is the time noted in session storage at the last
    reload for a lost device (0: none), `now` the time of this loss, `canStore` whether the note can
    be written and read back. -/
def deviceLossAction (window last now : Nat) (canStore : Bool) : DeviceLossAction :=
  if 0 < last ∧ now - last < window then DeviceLossAction.lostAgain
  else if canStore then DeviceLossAction.reload
  else DeviceLossAction.notRestored

/-- `src/ProGPU.Browser/BrowserAssets/progpu-browser.js` (L2953-L2985): `reloadAfterDeviceLoss` reloads
    the page only when it has noted the time of the reload, and a device lost again within the window
    after such a reload is reported, never reloaded: a browser that loses its device right after every
    start cannot make the page reload without end. -/
theorem browser_assets_progpu_browser_device_loss_reloads_once
    (window last now later : Nat) (canStore laterCanStore : Bool)
    (hnow : 0 < now) (hlater : later - now < window) :
    (deviceLossAction window last now canStore = DeviceLossAction.reload → canStore = true) ∧
    deviceLossAction window now later laterCanStore = DeviceLossAction.lostAgain := by
  constructor
  · unfold deviceLossAction
    by_cases hrecent : 0 < last ∧ now - last < window
    · simp [hrecent]
    · cases canStore <;> simp [hrecent]
  · unfold deviceLossAction
    simp [hnow, hlater]

end ProGpuLean.Src.ProGPUBrowser.AssetsFiles
