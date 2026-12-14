/-!
  # ProGpuLean.Src.ProGPURust.Text.Preparation
-/

namespace ProGpuLean.Src.ProGPURust.Text.Preparation

def scriptRecOff (start i : Nat) : Nat := start + 2 + i * 6

theorem gsub_script_list_6b_records_disjoint (start i j : Nat) (h : i < j) :
    scriptRecOff start i + 6 ≤ scriptRecOff start j := by
  unfold scriptRecOff
  omega

end ProGpuLean.Src.ProGPURust.Text.Preparation
