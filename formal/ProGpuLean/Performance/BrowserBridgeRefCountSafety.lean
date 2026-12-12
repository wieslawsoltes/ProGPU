/-!
  # ProGpuLean.Performance.BrowserBridgeRefCountSafety

  Deep C++/WASM handle-lifetime & refcount-overflow safety proof
  (`src/ProGPU.Native/browser/Bridge/progpu_native_browser_bridge.cpp`):
  - `add_ref_handle` (`progpu_native_browser_bridge.cpp:387-393`):
    saturating increment at `UINT32_MAX` prevents `uint32_t` wraparound to `0`,
    eliminating premature handle release / use-after-free on long-lived browser handles.
-/

namespace ProGpuLean.Performance.BrowserBridgeRefCountSafety

def u32MaxNat : Nat := 4294967295

/-- Saturating `ref_count` increment (`progpu_native_browser_bridge.cpp:389-391`). -/
def bridgeAddRefFixed (rc : Nat) : Nat :=
  if rc < u32MaxNat then rc + 1 else rc

theorem bridge_add_ref_never_wraps_to_zero (rc : Nat) (hpos : 1 ≤ rc) (hle : rc ≤ u32MaxNat) :
    1 ≤ bridgeAddRefFixed rc ∧ bridgeAddRefFixed rc ≤ u32MaxNat ∧ bridgeAddRefFixed u32MaxNat = u32MaxNat := by
  unfold bridgeAddRefFixed u32MaxNat at *
  refine ⟨?_, ?_, by decide⟩
  · split <;> omega
  · split <;> omega

end ProGpuLean.Performance.BrowserBridgeRefCountSafety
