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

/-- Per-thread browser bridge reset generation model (`progpu_native_browser_bridge.cpp`):
    resetting thread `t` strictly advances `t`'s generation and leaves every distinct thread's
    generation untouched. -/
def bridgeResetThread (gens : Nat → Nat) (t : Nat) : Nat → Nat :=
  fun u => if u = t then gens u + 1 else gens u

theorem browser_bridge_generation_monotonic_and_isolated (gens : Nat → Nat) (t u : Nat) :
    gens t < bridgeResetThread gens t t ∧
    (u ≠ t → bridgeResetThread gens t u = gens u) := by
  unfold bridgeResetThread
  refine ⟨?_, ?_⟩
  · simp
  · intro hne
    simp [hne]

end ProGpuLean.Src.ProGPUNative.Browser.Bridge
