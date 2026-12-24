/-!
  # ProGpuLean.Src.ProGPUNative.Browser.Npm.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Browser.Npm.Root

-- ============================================================================
-- 4. `src/ProGPU.Native/browser` & `browser/npm`: 64 MiB transport & npm pack
-- ============================================================================
def browserTransportLimit : Nat := 64 * 1024 * 1024

/-- `Writer.grow(size)` in `src/ProGPU.Native/browser/npm/scene.js:58-63`. -/
def browserWriterGrow (cap len size : Nat) : Option Nat :=
  if len + size > browserTransportLimit then none
  else if len + size ≤ cap then some cap
  else some (min browserTransportLimit (max (cap * 2) (len + size)))

theorem browser_writer_grow_rejects_over_64mib (cap len size : Nat)
    (h : len + size > browserTransportLimit) :
    browserWriterGrow cap len size = none := by
  unfold browserWriterGrow
  simp [h]

theorem browser_writer_grow_sufficient_and_bounded (cap len size : Nat)
    (hcap : cap ≤ browserTransportLimit)
    (hfit : len + size ≤ browserTransportLimit) :
    ∃ newCap, browserWriterGrow cap len size = some newCap ∧
      len + size ≤ newCap ∧ newCap ≤ browserTransportLimit := by
  unfold browserWriterGrow
  have hnot : ¬(len + size > browserTransportLimit) := by omega
  simp only [hnot, ↓reduceIte]
  split
  · exact ⟨cap, rfl, by assumption, hcap⟩
  · refine ⟨min browserTransportLimit (max (cap * 2) (len + size)), rfl, ?_, ?_⟩
    · omega
    · omega

/-- Monotone gradient stops check (`scene.js:42-50`). -/
def isMonotoneStops : List Nat → Bool
  | [] => true
  | [_] => true
  | a :: b :: rest => decide (a ≤ b) && isMonotoneStops (b :: rest)

def gradientStopsValid (stops : List Nat) (maxOffset : Nat) : Bool :=
  2 ≤ stops.length && stops.length ≤ 65536 &&
  isMonotoneStops stops &&
  stops.all (fun off => off ≤ maxOffset)

theorem gradient_stops_valid_bounds (stops : List Nat) (maxOffset : Nat)
    (h : gradientStopsValid stops maxOffset = true) :
    2 ≤ stops.length ∧ stops.length ≤ 65536 := by
  unfold gradientStopsValid at h
  simp only [Bool.and_eq_true, decide_eq_true_eq] at h
  exact ⟨h.1.1.1, h.1.1.2⟩

end ProGpuLean.Src.ProGPUNative.Browser.Npm.Root
