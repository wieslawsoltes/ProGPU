/-!
  # ProGpuLean.Src.ProGPUWinRT.Properties
-/

namespace ProGpuLean.Src.ProGPUWinRT.Properties

def winrtFriends : List String := ["ProGPU.WinUI"]

theorem winrt_assembly_internals_visible_to_winui_only :
    winrtFriends.length = 1 ∧ winrtFriends = ["ProGPU.WinUI"] := by
  decide

end ProGpuLean.Src.ProGPUWinRT.Properties
