/-!
  # ProGpuLean.Src.ProGPU.Media.Editing
-/

namespace ProGpuLean.Media.Editing

theorem aac_timeline_clip_duration_partition_conserved (clipDur rawLead rawAud : Nat) :
    let leading := min rawLead clipDur
    let audible := min rawAud (clipDur - leading)
    let trailing := clipDur - leading - audible
    leading + audible + trailing = clipDur := by
  dsimp
  omega

end ProGpuLean.Media.Editing
