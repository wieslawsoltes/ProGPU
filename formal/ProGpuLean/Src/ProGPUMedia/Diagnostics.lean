/-!
  # ProGpuLean.Src.ProGPUMedia.Diagnostics
-/

namespace ProGpuLean.Src.ProGPUMedia.Diagnostics

structure MediaDiagSnapshot where
  hwDecoded : Bool
  presented : Nat
  dropped : Nat
  videoQ : Nat
  audioQ : Nat
  audioLatency : Nat
  deriving DecidableEq, Repr

def emptyMediaDiag : MediaDiagSnapshot := ⟨false, 0, 0, 0, 0, 0⟩

theorem media_diagnostics_empty_baseline_zeroed :
    emptyMediaDiag.hwDecoded = false ∧
    emptyMediaDiag.presented + emptyMediaDiag.dropped = 0 ∧
    emptyMediaDiag.videoQ + emptyMediaDiag.audioQ + emptyMediaDiag.audioLatency = 0 := by
  decide

end ProGpuLean.Src.ProGPUMedia.Diagnostics
