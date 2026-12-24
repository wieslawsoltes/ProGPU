/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.Mil
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.Mil

def milPacketValid (bytes remaining : Nat) : Bool :=
  bytes ≥ 8 && bytes % 4 == 0 && bytes ≤ remaining

/-- Every valid MIL packet strictly reduces `remaining` by at least 8 bytes and stays 4-byte aligned. -/
theorem mil_packet_strict_progress (bytes remaining : Nat)
    (hValid : milPacketValid bytes remaining = true) :
    remaining - bytes + 8 ≤ remaining ∧ bytes % 4 = 0 := by
  unfold milPacketValid at hValid
  simp only [Bool.and_eq_true, decide_eq_true_eq, beq_iff_eq] at hValid
  omega

end ProGpuLean.Src.ProGPURust.NativeScene.Mil
