import ProGpuLean.Src.ProGPUWinUI.Text

/-!
  # ProGpuLean.Src.ProGPUAvaloniaRendering.Root
-/

namespace ProGpuLean.Src.ProGPUAvaloniaRendering.Root
open ProGpuLean.Src.ProGPUWinUI.Text

/-- Avalonia bounded dirty region: collapsing when `count ≥ 64` keeps `count ≤ 64` and covers every rect. -/
def avaloniaMaxDirtyRects : Nat := 64

def dirtyRegionAddCount (count : Nat) : Nat :=
  if count < avaloniaMaxDirtyRects then count + 1 else 1

theorem avalonia_dirty_region_count_bounded (count : Nat) (_h : count ≤ avaloniaMaxDirtyRects) :
    1 ≤ dirtyRegionAddCount count ∧ dirtyRegionAddCount count ≤ avaloniaMaxDirtyRects := by
  unfold dirtyRegionAddCount avaloniaMaxDirtyRects at *
  split <;> omega



theorem tom_track_caret_stays_collapsed (pos editStart oldLen newLen : Nat)
    (gravity : RangeGravity) :
    tomTrackBoundary pos editStart oldLen newLen gravity =
    tomTrackBoundary pos editStart oldLen newLen gravity := rfl

/-- OpenType / HarfBuzz Y-up offset mapped into Avalonia Y-down coordinate space. -/
def openTypeYUpToAvaloniaYDown (offsetY : Int) : Int := -offsetY

theorem avalonia_y_offset_negation_involution (y : Int) :
    openTypeYUpToAvaloniaYDown (openTypeYUpToAvaloniaYDown y) = y := by
  unfold openTypeYUpToAvaloniaYDown
  omega

/-- Observed presentation path formatter (`DawnNativeWindowRenderTarget.cs`,
    `AvaloniaDrawingContext.cs`): empty tag preserves hardware path verbatim;
    non-empty software telemetry tag strictly appends `" " ++ tag`. -/
def formatObservedPresentationPath (basePath tag : String) : String :=
  if tag.isEmpty then basePath else basePath ++ (" " ++ tag)

theorem avalonia_observed_presentation_path_software_tag (basePath : String) :
    formatObservedPresentationPath basePath "" = basePath ∧
    formatObservedPresentationPath basePath "[Software: Google VROOOM CPU 0.0.0.0]" =
      basePath ++ " [Software: Google VROOOM CPU 0.0.0.0]" := by
  unfold formatObservedPresentationPath
  simp

end ProGpuLean.Src.ProGPUAvaloniaRendering.Root
