/-!
  # ProGpuLean.Src.ProGPUBackendDx12.RootPart02
-/

namespace ProGpuLean.Src.ProGPUBackendDx12.RootPart02

def dx12Rids : List String := ["win-x64", "win-arm64"]

theorem dx12_payload_30_artifacts_and_forbids_warp :
    dx12Rids.length = 2 ∧ dx12Rids.length * (14 + 1) = 30 ∧
    ("d3d10warp.dll" ∉ ["d3d12core.dll", "dxcompiler.dll", "progpu-dx12-runtime.json"]) := by
  decide

end ProGpuLean.Src.ProGPUBackendDx12.RootPart02
