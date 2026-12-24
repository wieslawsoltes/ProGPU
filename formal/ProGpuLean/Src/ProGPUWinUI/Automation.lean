/-!
  # ProGpuLean.Src.ProGPUWinUI.Automation
-/

namespace ProGpuLean.Src.ProGPUWinUI.Automation

theorem automation_runtime_id_u64_split_bijection (id : Nat) (hid : id < 2 ^ 64) :
    let hi := id / 2 ^ 32
    let lo := id % 2 ^ 32
    hi < 2 ^ 32 ∧ lo < 2 ^ 32 ∧ hi * 2 ^ 32 + lo = id := by
  dsimp
  omega

end ProGpuLean.Src.ProGPUWinUI.Automation
