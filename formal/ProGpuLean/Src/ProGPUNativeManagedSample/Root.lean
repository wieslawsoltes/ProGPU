/-!
  # ProGpuLean.Src.ProGPUNativeManagedSample.Root
-/

namespace ProGpuLean.Src.ProGPUNativeManagedSample.Root

-- 17. src/ProGPU.Native.ManagedSample (`Program.cs:L32-37`)
def managedSampleDims (softwareQual : Bool) : Nat × Nat :=
  if softwareQual then (640 / 2, 360 / 2) else (640, 360)

theorem managed_sample_dims_positive_and_exact_half :
    let (sw, sh) := managedSampleDims true
    let (fw, fh) := managedSampleDims false
    sw * 2 = fw ∧ sh * 2 = fh ∧ 0 < sw * sh := by
  decide

end ProGpuLean.Src.ProGPUNativeManagedSample.Root
