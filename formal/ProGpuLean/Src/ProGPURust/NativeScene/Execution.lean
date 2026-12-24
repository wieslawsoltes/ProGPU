import ProGpuLean.Core.Models.RasterAndBatching

/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.Execution
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.Execution
open ProGpuLean.Core.Models.RasterAndBatching

structure PhysicalRect where
  x : Nat
  y : Nat
  w : Nat
  h : Nat
  deriving DecidableEq, Repr

def PhysicalRect.intersect (a b : PhysicalRect) : PhysicalRect :=
  let x1 := max a.x b.x
  let y1 := max a.y b.y
  let x2 := min (a.x + a.w) (b.x + b.w)
  let y2 := min (a.y + a.h) (b.y + b.h)
  if x2 > x1 ∧ y2 > y1 then ⟨x1, y1, x2 - x1, y2 - y1⟩
  else ⟨0, 0, 0, 0⟩

theorem scissor_intersect_comm (a b : PhysicalRect) :
    a.intersect b = b.intersect a := by
  unfold PhysicalRect.intersect
  have h1 : max a.x b.x = max b.x a.x := Nat.max_comm _ _
  have h2 : max a.y b.y = max b.y a.y := Nat.max_comm _ _
  have h3 : min (a.x + a.w) (b.x + b.w) = min (b.x + b.w) (a.x + a.w) := Nat.min_comm _ _
  have h4 : min (a.y + a.h) (b.y + b.h) = min (b.y + b.h) (a.y + a.h) := Nat.min_comm _ _
  rw [h1, h2, h3, h4]

theorem scissor_intersect_contained_left (a b : PhysicalRect) :
    let r := a.intersect b
    r.w > 0 → a.x ≤ r.x ∧ r.x + r.w ≤ a.x + a.w ∧ a.y ≤ r.y ∧ r.y + r.h ≤ a.y + a.h := by
  dsimp only [PhysicalRect.intersect]
  split
  · intro _; dsimp only; omega
  · intro h; simp at h



/-- Applying `a.mul b` equals applying `a` followed by applying `b`! -/
theorem affine_apply_mul (a b : Affine2D) (x y : Int) :
    (a.mul b).apply x y =
      let p := a.apply x y
      b.apply p.1 p.2 := by
  simp only [Affine2D.mul, Affine2D.apply]
  apply Prod.ext
  · simp only [Int.mul_add, Int.add_mul, Int.mul_assoc]
    omega
  · simp only [Int.mul_add, Int.add_mul, Int.mul_assoc]
    omega

def SCENE_MAX_STACK_DEPTH : Nat := 64

/-- `NativeScissor` intersection is commutative. -/
theorem scissor_intersect_comm_2 (a b : ScissorRect) :
    a.intersect b = b.intersect a := by
  unfold ScissorRect.intersect
  rw [Nat.max_comm a.x b.x, Nat.max_comm a.y b.y,
      Nat.min_comm (a.x + a.w) (b.x + b.w), Nat.min_comm (a.y + a.h) (b.y + b.h)]

/-- `NativeScissor` intersection is idempotent (`a ∩ a = a`). -/
theorem scissor_intersect_idem (a : ScissorRect) :
    a.intersect a = a := by
  cases a
  simp only [ScissorRect.intersect, Nat.max_self, Nat.min_self]
  congr 1 <;> omega

/-- `NativeScissor` intersection monotonically shrinks:
    width/height never exceed either operand, and every non-empty intersection lies
    strictly inside BOTH `a` and `b`! (When disjoint, `w = 0` or `h = 0` represents empty clip.) -/
theorem scissor_intersect_shrinks (a b : ScissorRect) :
    let c := a.intersect b
    a.x ≤ c.x ∧ a.y ≤ c.y ∧ b.x ≤ c.x ∧ b.y ≤ c.y ∧
    c.w ≤ a.w ∧ c.h ≤ a.h ∧ c.w ≤ b.w ∧ c.h ≤ b.h ∧
    (c.w > 0 → c.x + c.w ≤ a.x + a.w ∧ c.x + c.w ≤ b.x + b.w) ∧
    (c.h > 0 → c.y + c.h ≤ a.y + a.h ∧ c.y + c.h ≤ b.y + b.h) := by
  simp only [ScissorRect.intersect]
  omega

/-- Bounded save/restore cursor (`NativeStateCursor`, `SCENE_MAX_STACK_DEPTH = 64`). -/
def cursorSave {α : Type} (stack : List α) (cur : α) : Option (List α) :=
  if stack.length < SCENE_MAX_STACK_DEPTH then some (cur :: stack) else none

def cursorRestore {α : Type} (stack : List α) : Option (α × List α) :=
  match stack with
  | [] => none
  | top :: rest => some (top, rest)

theorem cursor_restore_after_save {α : Type} (stack : List α) (cur : α)
    (h : stack.length < SCENE_MAX_STACK_DEPTH) :
    (cursorSave stack cur).bind cursorRestore = some (cur, stack) := by
  simp [cursorSave, cursorRestore, h]

end ProGpuLean.Src.ProGPURust.NativeScene.Execution
