import ProGpuLean.Core.Models.ManagedAndPlatformUnits

/-!
  # ProGpuLean.Src.ProGPUAvaloniaSilkNetV11.Root
-/

namespace ProGpuLean.Src.ProGPUAvaloniaSilkNetV11.Root
open ProGpuLean.Core.Models.ManagedAndPlatformUnits

-- 7. src/ProGPU.Avalonia.SilkNet.V11 (`ProGPU.Avalonia.SilkNet.V11.csproj`)
def silkNetV11Contract : V11ProjectContract :=
  ⟨"net10.0", true, "Avalonia.SilkNet", true, "11.3.20"⟩

theorem avalonia_silknet_v11_contract_valid :
    silkNetV11Contract.isPackable = true ∧
    silkNetV11Contract.definesAvalonia11 = true ∧
    silkNetV11Contract.assemblyName = "Avalonia.SilkNet" := by
  decide

end ProGpuLean.Src.ProGPUAvaloniaSilkNetV11.Root
