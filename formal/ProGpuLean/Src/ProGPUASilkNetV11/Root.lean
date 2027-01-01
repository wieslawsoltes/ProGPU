import ProGpuLean.Core.Models.ManagedAndPlatformUnits

/-!
  # ProGpuLean.Src.ProGPUASilkNetV11.Root
-/

namespace ProGpuLean.Src.ProGPUASilkNetV11.Root
open ProGpuLean.Core.Models.ManagedAndPlatformUnits

-- 7. src/ProGPU.A.SilkNet.V11 (`ProGPU.A.SilkNet.V11.csproj`)
def silkNetV11Contract : V11ProjectContract :=
  ⟨"net10.0", true, "ProGPU.A.SilkNet", true, "11.3.20"⟩

theorem avalonia_silknet_v11_contract_valid :
    silkNetV11Contract.isPackable = true ∧
    silkNetV11Contract.definesAvalonia11 = true ∧
    silkNetV11Contract.assemblyName = "ProGPU.A.SilkNet" := by
  decide

end ProGpuLean.Src.ProGPUASilkNetV11.Root
