/-!
  # ProGpuLean.Src.ProGPU.WinUI.Documents
-/

namespace ProGpuLean.WinUI.Documents

def rebasePos (pos oldOff newOff : Int) : Int := pos + (newOff - oldOff)

theorem rich_block_rebase_preserves_rel_offset_and_collapses (pos off0 off1 off2 : Int) :
    rebasePos pos off0 off1 - off1 = pos - off0 ∧
    rebasePos pos off0 off0 = pos ∧
    rebasePos (rebasePos pos off0 off1) off1 off2 = rebasePos pos off0 off2 := by
  unfold rebasePos
  omega

end ProGpuLean.WinUI.Documents
