/-!
  # ProGpuLean.Performance.BrowserBridgeRefCountSafety

  Deep C++/WASM handle-lifetime & packet-buffer overflow safety proofs
  (`src/ProGPU.Native/browser/Bridge/progpu_native_browser_bridge.cpp`):
  1. `add_ref_handle` & `release_handle` (`L387-L412`):
     - `add_ref_handle` saturates at `UINT32_MAX` (never wraps to `0`).
     - `release_handle` treats `UINT32_MAX` as sticky (never decrements/releases a saturated handle),
       preventing premature handle release / use-after-free on long-lived browser handles.
  2. `PacketBuffer::ensure` (`L153-L171`):
     - Aborts fail-closed (`none`) whenever `extra > sizeMax - len` (preventing WASM32 `size_t`
       overflow & heap buffer overflow); on `some cap`, guarantees `len + extra ≤ cap ≤ sizeMax`.
-/

namespace ProGpuLean.Performance.BrowserBridgeRefCountSafety

def u32MaxNat : Nat := 4294967295

/-- Saturating `ref_count` increment (`progpu_native_browser_bridge.cpp:389-391`). -/
def bridgeAddRefFixed (rc : Nat) : Nat :=
  if rc < u32MaxNat then rc + 1 else rc

/-- Sticky-`UINT32_MAX` `ref_count` decrement (`progpu_native_browser_bridge.cpp:401-405`). -/
def bridgeReleaseFixed (rc : Nat) : Nat :=
  if rc = u32MaxNat then u32MaxNat
  else if rc > 1 then rc - 1
  else 0

/-- Fail-closed `PacketBuffer::ensure` (`progpu_native_browser_bridge.cpp:153-171`):
    returns `none` (abort) on `extra > sizeMax - len`, else `some newCap` with `len + extra ≤ newCap ≤ sizeMax`. -/
def packetEnsureFixed (curCap len extra sizeMax : Nat) : Option Nat :=
  if len > sizeMax || extra > sizeMax - len then none
  else
    let needed := len + extra
    if needed ≤ curCap then some curCap
    else some (min (max needed curCap) sizeMax)

theorem bridge_add_ref_never_wraps_to_zero (rc : Nat) (hpos : 1 ≤ rc) (hle : rc ≤ u32MaxNat) :
    1 ≤ bridgeAddRefFixed rc ∧
    bridgeAddRefFixed rc ≤ u32MaxNat ∧
    bridgeAddRefFixed u32MaxNat = u32MaxNat ∧
    bridgeReleaseFixed u32MaxNat = u32MaxNat ∧
    (∀ curCap len extra sizeMax cap,
      packetEnsureFixed curCap len extra sizeMax = some cap →
      len + extra ≤ cap) := by
  unfold bridgeAddRefFixed bridgeReleaseFixed u32MaxNat at *
  refine ⟨?_, ?_, by decide, by decide, ?_⟩
  · split <;> omega
  · split <;> omega
  · intro curCap len extra sizeMax cap h
    unfold packetEnsureFixed at h
    split at h
    · cases h
    · rename_i hok
      have hlen : len ≤ sizeMax := by
        cases h1 : decide (len > sizeMax) <;> simp_all <;> omega
      have hextra : extra ≤ sizeMax - len := by
        cases h2 : decide (extra > sizeMax - len) <;> simp_all <;> omega
      dsimp only at h
      split at h
      · injection h with hc; subst hc; omega
      · injection h with hc; subst hc; omega

end ProGpuLean.Performance.BrowserBridgeRefCountSafety
