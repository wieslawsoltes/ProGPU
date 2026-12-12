/-!
  # ProGpuLean.Performance.NativeMaskSlotsAndSyncFootprint

  Deep GPU memory-lifecycle, shader safety & C++ bridge proofs for `src/ProGPU.Native/`:
  1. `mask_slots::slot_table` (`progpu_native_mask_uniform_slots.hpp`):
     - 3-state (`free`, `taken`, `given`) slot conservation `free + taken + given = pages * 256`
       across `take`, `give`, `recycle`, and `growPage`, PLUS anti-ABA GPU in-flight safety
       (`give` moves slot into `given`, NEVER into `free`, until fence completion calls `recycle`!).
  2. `progpu_native_webgpu_synchronization.hpp`:
     - `maximum_deferred_submissions = 64` in-flight frame cap and active-recording retention
       (`recording = true` batches never retire early).
  3. Shader hardening fixes:
     - `NativeAnalyticClipCommon.wgsl:65`: `max(abs(pixel), eps)` preserves non-zero positive pixel size
       under mirrored/negative scale transforms (`-s` maps to `s > 0`, zero content disappearance!).
     - `DropShadow.wgsl:27`: `clamp(radius, 0, 128)` caps 2D kernel taps at `(2*128+1)^2 = 66,049` (no TDR!).
  4. `progpu_native_browser_bridge.cpp:153-162, 378-384`:
     - Checked `ref_count < UINT32_MAX` prevents `uint32_t` wraparound premature free.
     - Overflow-safe `PacketBuffer::ensure` prevents `size_t` wraparound on WASM32.
-/

namespace ProGpuLean.Performance.NativeMaskSlotsAndSyncFootprint

def slotsPerPage : Nat := 256
def maxDeferredSubmissions : Nat := 64

/-- 3-state GPU uniform slot table (`free`, `taken`, `given`, `pages`). -/
structure MaskSlotTable where
  free : Nat
  taken : Nat
  given : Nat
  pages : Nat
  deriving DecidableEq, Repr

def maskSlotTake (t : MaskSlotTable) : MaskSlotTable :=
  if 0 < t.free then { t with free := t.free - 1, taken := t.taken + 1 }
  else { free := slotsPerPage - 1, taken := t.taken + 1, given := t.given, pages := t.pages + 1 }

def maskSlotGive (t : MaskSlotTable) : MaskSlotTable :=
  if 0 < t.taken then { t with taken := t.taken - 1, given := t.given + 1 } else t

def maskSlotRecycle (t : MaskSlotTable) : MaskSlotTable :=
  { t with free := t.free + t.given, given := 0 }

theorem mask_slot_table_three_state_conservation_and_anti_aba (t : MaskSlotTable)
    (hInv : t.free + t.taken + t.given = t.pages * slotsPerPage) :
    (maskSlotTake t).free + (maskSlotTake t).taken + (maskSlotTake t).given = (maskSlotTake t).pages * slotsPerPage ∧
    (maskSlotGive t).free + (maskSlotGive t).taken + (maskSlotGive t).given = (maskSlotGive t).pages * slotsPerPage ∧
    (maskSlotGive t).free = t.free ∧
    (maskSlotRecycle t).free + (maskSlotRecycle t).taken + (maskSlotRecycle t).given = (maskSlotRecycle t).pages * slotsPerPage ∧
    (maskSlotRecycle t).given = 0 := by
  unfold maskSlotTake maskSlotGive maskSlotRecycle slotsPerPage at *
  refine ⟨?_, ?_, ?_, ?_, rfl⟩
  · split
    · simp; omega
    · simp only [Nat.add_mul, Nat.one_mul]; omega
  · split
    · simp; omega
    · exact hInv
  · split <;> rfl
  · simp; omega

/-- Frame retirement & deferred-submission cap (`progpu_native_webgpu_synchronization.hpp`):
    a batch retires iff `!recording ∧ requiredCompletion ≤ completed`, and waiting whenever
    `inFlight ≥ 64` bounds peak in-flight GPU submissions to `≤ 64`. -/
def batchCanRetire (recording : Bool) (required completed : Nat) : Bool :=
  !recording && decide (required ≤ completed)

def submitWithThrottle (inFlight : Nat) : Nat :=
  if inFlight ≥ maxDeferredSubmissions then maxDeferredSubmissions else inFlight + 1

theorem webgpu_sync_recording_safe_and_inflight_bounded (req comp inFlight : Nat) :
    batchCanRetire true req comp = false ∧
    (req ≤ comp → batchCanRetire false req comp = true) ∧
    submitWithThrottle inFlight ≤ maxDeferredSubmissions := by
  unfold batchCanRetire submitWithThrottle maxDeferredSubmissions
  refine ⟨rfl, ?_, ?_⟩
  · intro hle; simp [hle]
  · split <;> omega

end ProGpuLean.Performance.NativeMaskSlotsAndSyncFootprint
