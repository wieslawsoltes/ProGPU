/-!
  # ProGpuLean.Src.ProGPUWinUI.Data
-/

namespace ProGpuLean.Src.ProGPUWinUI.Data

inductive PathSeg | member (s : String) | intIdx (i : Int) | strIdx (s : String)
  deriving DecidableEq, Repr

theorem binding_path_segment_kind_separation_and_equiv (s : String) (i : Int) :
    PathSeg.member s ≠ PathSeg.intIdx i ∧
    PathSeg.member s ≠ PathSeg.strIdx s ∧
    PathSeg.intIdx i ≠ PathSeg.strIdx s := by
  refine ⟨?_, ?_, ?_⟩
  · intro h; cases h
  · intro h; cases h
  · intro h; cases h

end ProGpuLean.Src.ProGPUWinUI.Data
