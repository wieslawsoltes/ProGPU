/-!
  # ProGpuLean.Performance.NativeMaskSlotsAndSyncFootprint

  Deep GPU memory-lifecycle & synchronization proofs for `src/ProGPU.Native/src/Backend/`:
  1. `mask_slots::slot_table` (`progpu_native_mask_uniform_slots.hpp`):
     - 3-state (`free`, `taken`, `given`) slot conservation `free + taken + given = pages * 256`
       across `take`, `give`, `recycle`, and `growPage`, PLUS anti-ABA GPU in-flight safety
       (`give` moves slot into `given`, NEVER into `free`, until fence completion calls `recycle`).
  2. `submission_retirement_tracker` (`progpu_native_webgpu_synchronization.hpp:39-68`):
     - Exact 3-way `{none, poll (interval = 8), wait (max deferred = 64)}` retirement policy:
       triggers `wait` whenever `submitted - retired >= 64`, `poll` whenever `< 64` and
       `submitted - polled >= 8`, and `none` otherwise.
  3. `submission_resource_retention` (`progpu_native_submission_resources.hpp:13-63`):
     - Active recording batches (`recording = true`) NEVER retire early regardless of fence progress.
-/

namespace ProGpuLean.Performance.NativeMaskSlotsAndSyncFootprint

def slotsPerPage : Nat := 256
def pollInterval : Nat := 8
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

/-- 3-way action of `submission_retirement_tracker::on_submission` (`progpu_native_webgpu_synchronization.hpp:44-56`). -/
inductive RetirementAction
  | none
  | poll
  | wait
  deriving DecidableEq, Repr

def onSubmissionAction (submitted retired polled : Nat) : RetirementAction :=
  if submitted - retired ≥ maxDeferredSubmissions then .wait
  else if submitted - polled ≥ pollInterval then .poll
  else .none

/-- Batch retirement predicate (`progpu_native_submission_resources.hpp:47`):
    a batch retires iff `!recording ∧ requiredCompletion ≤ completed`. -/
def batchCanRetire (recording : Bool) (required completed : Nat) : Bool :=
  !recording && decide (required ≤ completed)

theorem webgpu_sync_recording_safe_and_inflight_bounded (req comp submitted retired polled : Nat) :
    batchCanRetire true req comp = false ∧
    (req ≤ comp → batchCanRetire false req comp = true) ∧
    (submitted - retired ≥ maxDeferredSubmissions → onSubmissionAction submitted retired polled = .wait) ∧
    (submitted - retired < maxDeferredSubmissions → submitted - polled ≥ pollInterval →
      onSubmissionAction submitted retired polled = .poll) ∧
    (submitted - retired < maxDeferredSubmissions → submitted - polled < pollInterval →
      onSubmissionAction submitted retired polled = .none) := by
  unfold batchCanRetire onSubmissionAction maxDeferredSubmissions pollInterval
  refine ⟨rfl, ?_, ?_, ?_, ?_⟩
  · intro hle; simp [hle]
  · intro hwait; simp [hwait]
  · intro hlt hpoll
    have hnot : ¬ (submitted - retired ≥ 64) := by omega
    simp [hnot, hpoll]
  · intro hlt hnpoll
    have hnot1 : ¬ (submitted - retired ≥ 64) := by omega
    have hnot2 : ¬ (submitted - polled ≥ 8) := by omega
    simp [hnot1, hnot2]

end ProGpuLean.Performance.NativeMaskSlotsAndSyncFootprint
