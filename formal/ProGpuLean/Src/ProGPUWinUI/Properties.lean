/-!
  # ProGpuLean.Src.ProGPUWinUI.Properties
-/

namespace ProGpuLean.Src.ProGPUWinUI.Properties

def winuiFriends : List String := ["ProGPU.Avalonia", "ProGPU.Tests", "ProGPU.Tests.Headless"]

theorem winui_assembly_internals_visible_to_3_friends :
    winuiFriends.length = 3 ∧ winuiFriends.Nodup ∧ ("ProGPU.Tests.Headless" ∈ winuiFriends) := by
  decide

end ProGpuLean.Src.ProGPUWinUI.Properties
