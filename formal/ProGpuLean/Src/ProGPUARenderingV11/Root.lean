import ProGpuLean.Core.Models.ManagedAndPlatformUnits

/-!
  # ProGpuLean.Src.ProGPUARenderingV11.Root
-/

namespace ProGpuLean.Src.ProGPUARenderingV11.Root
open ProGpuLean.Core.Models.ManagedAndPlatformUnits

def renderingV11Contract : V11ProjectContract :=
  ⟨"net10.0", true, "ProGPU.A.Rendering", true, "11.3.20"⟩

theorem avalonia_rendering_v11_contract_valid :
    renderingV11Contract.isPackable = true ∧
    renderingV11Contract.definesAvalonia11 = true ∧
    renderingV11Contract.tfm = "net10.0" := by
  decide

end ProGpuLean.Src.ProGPUARenderingV11.Root
