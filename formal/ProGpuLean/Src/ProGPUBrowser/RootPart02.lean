/-!
  # ProGpuLean.Src.ProGPUBrowser.RootPart02
-/

namespace ProGpuLean.Src.ProGPUBrowser.RootPart02

def MAX_SAFE_JS_INT : Nat := 9007199254740991

def textureLimitLookup (storedGen reqGen val : Nat) : Option Nat :=
  if storedGen > 0 && storedGen ≤ MAX_SAFE_JS_INT && reqGen == storedGen && 1 ≤ val && val ≤ 4294967295
  then some val else none

theorem browser_texture_limits_gen_fence_sound (storedGen reqGen val out : Nat) :
    textureLimitLookup 0 reqGen val = none ∧
    (textureLimitLookup storedGen reqGen val = some out → storedGen = reqGen ∧ 1 ≤ out ∧ storedGen ≤ MAX_SAFE_JS_INT) := by
  unfold textureLimitLookup MAX_SAFE_JS_INT
  refine ⟨by simp, ?_⟩
  intro h
  split at h
  · rename_i hc; cases h
    simp only [Bool.and_eq_true, decide_eq_true_eq, beq_iff_eq] at hc
    omega
  · cases h

/-- `src/ProGPU.Browser/BrowserWebGpuMediaCompositionExportProvider.cs` &
    `BrowserWebGpuMediaCompositionThumbnailProvider.cs`: legacy Browser WebGPU providers
    fail closed whenever `hasComputeGraph = true`. -/
theorem browser_legacy_media_providers_reject_compute_graph (baseOk hasComputeGraph : Bool) :
    hasComputeGraph = true → (baseOk && !hasComputeGraph) = false := by
  intro h
  simp [h]

end ProGpuLean.Src.ProGPUBrowser.RootPart02
