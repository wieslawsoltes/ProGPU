/-!
  # ProGpuLean.Src.ProGPUMedia.Editing
-/

namespace ProGpuLean.Src.ProGPUMedia.Editing

theorem aac_timeline_clip_duration_partition_conserved (clipDur rawLead rawAud : Nat) :
    let leading := min rawLead clipDur
    let audible := min rawAud (clipDur - leading)
    let trailing := clipDur - leading - audible
    leading + audible + trailing = clipDur := by
  dsimp
  omega

/-- `src/ProGPU.Media/Editing/MediaCompositionExport.cs` & `IsoBmffFastMediaCompositionExportProvider.cs`:
    `HasComputeGraph` holds iff snapshot or non-empty payload is attached, and legacy fast
    export rejects compute-graph requests fail-closed. -/
theorem media_export_request_has_compute_graph_iff (hasSnapshot hasPayload baseOk : Bool) :
    let hasGraph := hasSnapshot || hasPayload
    let legacyAdmits := baseOk && !hasGraph
    (hasGraph = true ↔ hasSnapshot = true ∨ hasPayload = true) ∧
    (hasGraph = true → legacyAdmits = false) := by
  cases hasSnapshot <;> cases hasPayload <;> cases baseOk <;> simp

end ProGpuLean.Src.ProGPUMedia.Editing
