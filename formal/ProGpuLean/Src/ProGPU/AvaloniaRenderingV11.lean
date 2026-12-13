import ProGpuLean.Core.Models.DirectManagedAndPlatformUnits

/-!
  # ProGpuLean.Src.ProGPU.AvaloniaRenderingV11
-/

namespace ProGpuLean.DirectManaged

def renderingV11Contract : V11ProjectContract :=
  ⟨"net10.0", true, "Avalonia.ProGpu", true, "11.3.20"⟩

theorem avalonia_rendering_v11_contract_valid :
    renderingV11Contract.isPackable = true ∧
    renderingV11Contract.definesAvalonia11 = true ∧
    renderingV11Contract.tfm = "net10.0" := by
  decide

end ProGpuLean.DirectManaged
