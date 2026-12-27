/-!
  # ProGpuLean.Bindings.Rust.ProGPUNative.Root
-/

namespace ProGpuLean.Bindings.Rust.ProGPUNative.Root

/-- 8-byte arena alignment `align8(v) = (v + 7) & !7` (`scene_writer.rs:131`). -/
def align8 (v : Nat) : Nat := ((v + 7) / 8) * 8

theorem align8_ge (v : Nat) : v ≤ align8 v := by
  unfold align8; omega

theorem align8_dvd (v : Nat) : 8 ∣ align8 v := by
  unfold align8
  exact ⟨(v + 7) / 8, by omega⟩

theorem align8_minimal (v m : Nat) (hge : v ≤ m) (hdvd : 8 ∣ m) : align8 v ≤ m := by
  unfold align8
  rcases hdvd with ⟨k, rfl⟩
  omega

theorem align8_idempotent (v : Nat) : align8 (align8 v) = align8 v := by
  unfold align8; omega

/-- `SceneWriter::new` / `reset` nonzero ID check (`scene_writer.rs:199-225`). -/
def sceneWriterValidIds (sceneId generation : Nat) : Bool :=
  sceneId != 0 && generation != 0

theorem scene_writer_new_valid_iff (sceneId generation : Nat) :
    sceneWriterValidIds sceneId generation = true ↔ sceneId ≠ 0 ∧ generation ≠ 0 := by
  unfold sceneWriterValidIds
  simp

inductive SceneScope
  | save
  | layer
  deriving Repr, DecidableEq

inductive SceneWriteErr
  | invalidArgument
  | capacityExceeded
  | unbalancedStack
  deriving Repr, DecidableEq

def pushScope (maxDepth : Nat) (sc : SceneScope) (stack : List SceneScope) :
    Except SceneWriteErr (List SceneScope) :=
  if stack.length < maxDepth then
    .ok (sc :: stack)
  else
    .error .capacityExceeded

def popScope (expected : SceneScope) (stack : List SceneScope) :
    Except SceneWriteErr (List SceneScope) :=
  match stack with
  | top :: rest =>
    if top == expected then .ok rest else .error .unbalancedStack
  | [] => .error .unbalancedStack

def canBuildScene (stack : List SceneScope) : Bool :=
  stack.isEmpty

theorem scope_save_restore_roundtrip (maxDepth : Nat) (stack : List SceneScope)
    (hcap : stack.length < maxDepth) :
    (pushScope maxDepth .save stack >>= popScope .save) = .ok stack := by
  simp [pushScope, popScope, hcap, Bind.bind, Except.bind]

theorem scope_layer_push_pop_roundtrip (maxDepth : Nat) (stack : List SceneScope)
    (hcap : stack.length < maxDepth) :
    (pushScope maxDepth .layer stack >>= popScope .layer) = .ok stack := by
  simp [pushScope, popScope, hcap, Bind.bind, Except.bind]

theorem scope_mismatch_rejected (s1 s2 : SceneScope) (rest : List SceneScope)
    (hne : s1 ≠ s2) :
    popScope s2 (s1 :: rest) = .error .unbalancedStack := by
  have hbeq : (s1 == s2) = false := beq_false_of_ne hne
  simp [popScope, hbeq]

theorem scope_empty_pop_rejected (s : SceneScope) :
    popScope s [] = .error .unbalancedStack := rfl

theorem scope_build_requires_empty (stack : List SceneScope) :
    canBuildScene stack = true ↔ stack = [] := by
  cases stack <;> simp [canBuildScene]

def gamingMemoryBudgetValid (maxGpu suspendTarget : Nat) : Bool :=
  !(decide (0 < suspendTarget) && decide (0 < maxGpu) && decide (maxGpu < suspendTarget))

/-- `bindings/rust/progpu-native/src/gaming.rs`: `MemoryBudget::is_valid` accepts any budget
    where `suspendTarget <= maxGpu` or either bound is zero (unbounded). -/
theorem gaming_memory_budget_valid_iff (maxGpu suspendTarget : Nat) :
    gamingMemoryBudgetValid maxGpu suspendTarget = true ↔
      ¬ (0 < suspendTarget ∧ 0 < maxGpu ∧ maxGpu < suspendTarget) := by
  unfold gamingMemoryBudgetValid
  simp
  omega

end ProGpuLean.Bindings.Rust.ProGPUNative.Root
