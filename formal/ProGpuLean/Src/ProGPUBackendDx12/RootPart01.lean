/-!
  # ProGpuLean.Src.ProGPUBackendDx12.RootPart01
-/

namespace ProGpuLean.Src.ProGPUBackendDx12.RootPart01

/-- `ProGPU.Backend.Dx12.targets` RID selection (`win-x64` or `win-arm64` only). -/
def dx12RidSelected (rid : String) : Bool :=
  rid == "win-x64" || rid == "win-arm64"

theorem dx12_rid_windows_only (rid : String) :
    dx12RidSelected rid = true ↔ rid = "win-x64" ∨ rid = "win-arm64" := by
  unfold dx12RidSelected
  simp

end ProGpuLean.Src.ProGPUBackendDx12.RootPart01
