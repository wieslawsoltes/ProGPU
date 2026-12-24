/-!
  # ProGpuLean.Src.ProGPUWinUI.Dispatching
-/

namespace ProGpuLean.Src.ProGPUWinUI.Dispatching

structure DispatchQueues (α : Type) where
  highQ   : List α
  normalQ : List α
  lowQ    : List α

def DispatchQueues.dequeue {α : Type} (q : DispatchQueues α) : Option (α × DispatchQueues α) :=
  match q.highQ with
  | x :: xs => some (x, { q with highQ := xs })
  | [] =>
    match q.normalQ with
    | x :: xs => some (x, { q with normalQ := xs })
    | [] =>
      match q.lowQ with
      | x :: xs => some (x, { q with lowQ := xs })
      | [] => none

/-- Strict priority dominance: whenever `highQ` is non-empty, `dequeue` always pops from `highQ` in FIFO order. -/
theorem winui_dispatcher_high_dominates {α : Type} (x : α) (hs ns ls : List α) :
    (DispatchQueues.mk (x :: hs) ns ls).dequeue = some (x, ⟨hs, ns, ls⟩) := rfl

/-- `ShutdownDeferralTracker` refcount + seal state machine (`DispatcherQueue.cs`). -/
structure ShutdownTracker where
  activeCount : Nat
  sealed      : Bool
  completed   : Bool
  deriving DecidableEq, Repr

def ShutdownTracker.acquire (t : ShutdownTracker) : Option ShutdownTracker :=
  if t.sealed then none else some { t with activeCount := t.activeCount + 1 }

def ShutdownTracker.release (t : ShutdownTracker) : ShutdownTracker :=
  let c' := t.activeCount - 1
  { t with activeCount := c', completed := t.completed || (t.sealed && c' == 0) }

def ShutdownTracker.seal (t : ShutdownTracker) : ShutdownTracker :=
  { t with sealed := true, completed := t.completed || (t.activeCount == 0) }

/-- Releasing the last active deferral after sealing marks shutdown complete; sealing is absorbing. -/
theorem winui_shutdown_tracker_completes_at_zero (t : ShutdownTracker)
    (hSeal : t.sealed = true) (hOne : t.activeCount = 1) :
    t.release.completed = true ∧ t.release.activeCount = 0 := by
  unfold ShutdownTracker.release
  simp [hSeal, hOne]

theorem winui_shutdown_tracker_rejects_after_seal (t : ShutdownTracker) (hSeal : t.sealed = true) :
    t.acquire = none := by
  unfold ShutdownTracker.acquire
  simp [hSeal]

end ProGpuLean.Src.ProGPUWinUI.Dispatching
