/-!
  # ProGpuLean.Core.Models.ManagedAndPlatformUnits
-/

namespace ProGpuLean.Core.Models.ManagedAndPlatformUnits

-- 5. src/ProGPU.Avalonia.Rendering.V11 (`ProGPU.Avalonia.Rendering.V11.csproj`)
structure V11ProjectContract where
  tfm : String
  isPackable : Bool
  assemblyName : String
  definesAvalonia11 : Bool
  avaloniaVersion : String
  deriving Repr, DecidableEq

end ProGpuLean.Core.Models.ManagedAndPlatformUnits
