/-!
  # ProGpuLean.Src.ProGPUAvaloniaSilkNet.Root
-/

namespace ProGpuLean.Src.ProGPUAvaloniaSilkNet.Root

-- 6. src/ProGPU.Avalonia.SilkNet (`FramebufferStorage.cs:L23-45`)
def fbNextCapacity (cap req maxI32 : Nat) : Nat :=
  if cap == 0 then req
  else if cap ≤ maxI32 / 2 then max req (cap * 2)
  else req

theorem silknet_fb_growth_ge_req_and_no_overflow (cap req maxI32 : Nat)
    (hreq : cap ≤ req) :
    req ≤ fbNextCapacity cap req maxI32 ∧
    cap ≤ fbNextCapacity cap req maxI32 ∧
    (cap ≤ maxI32 / 2 → cap * 2 ≤ maxI32) := by
  unfold fbNextCapacity
  refine ⟨?_, ?_, by omega⟩
  · split
    · exact Nat.le_refl _
    · split <;> omega
  · split
    · exact hreq
    · split <;> omega

end ProGpuLean.Src.ProGPUAvaloniaSilkNet.Root
