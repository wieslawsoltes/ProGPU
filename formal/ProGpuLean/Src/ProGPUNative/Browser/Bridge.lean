/-!
  # ProGpuLean.Src.ProGPUNative.Browser.Bridge
-/

namespace ProGpuLean.Src.ProGPUNative.Browser.Bridge

def bridgeAlign8 (n : Nat) : Nat := ((n + 7) / 8) * 8

theorem browser_bridge_packet_align8_inductive_invariant (n : Nat) :
    16 % 8 = 0 ∧
    bridgeAlign8 n % 8 = 0 ∧
    n ≤ bridgeAlign8 n ∧ bridgeAlign8 n < n + 8 ∧
    bridgeAlign8 (bridgeAlign8 n) = bridgeAlign8 n := by
  unfold bridgeAlign8
  omega

end ProGpuLean.Src.ProGPUNative.Browser.Bridge
