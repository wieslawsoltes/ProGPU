/-!
  # ProGpuLean.Core.Models.DirectManagedAndPlatformUnits
-/

namespace ProGpuLean.DirectManaged

-- 5. src/ProGPU.Avalonia.Rendering.V11 (`ProGPU.Avalonia.Rendering.V11.csproj`)
structure V11ProjectContract where
  tfm : String
  isPackable : Bool
  assemblyName : String
  definesAvalonia11 : Bool
  avaloniaVersion : String
  deriving Repr, DecidableEq

end ProGpuLean.DirectManaged
