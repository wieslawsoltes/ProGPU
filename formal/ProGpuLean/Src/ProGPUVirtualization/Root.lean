/-!
  # ProGpuLean.Src.ProGPUVirtualization.Root
-/

namespace ProGpuLean.Src.ProGPUVirtualization.Root

def highestPow2AtMost (n : Nat) : Nat :=
  let rec go (fuel p : Nat) : Nat :=
    match fuel with
    | 0 => p
    | fuel' + 1 => if p * 2 ≤ n then go fuel' (p * 2) else p
  if n = 0 then 0 else go n 1

theorem virtualization_hipow2_examples :
    highestPow2AtMost 1 = 1 ∧
    highestPow2AtMost 3 = 2 ∧
    highestPow2AtMost 4 = 4 ∧
    highestPow2AtMost 5 = 4 ∧
    highestPow2AtMost 8 = 8 ∧
    highestPow2AtMost 1000 = 512 := by
  decide

/-- `VirtualizingScrollPanel` index clamping: for `itemsCount > 0`, `0 ≤ start ≤ end < itemsCount`. -/
def virtualViewportRange (scrollOffset viewHeight itemHeight itemsCount : Nat) : Nat × Nat :=
  if itemsCount = 0 ∨ itemHeight = 0 then (0, 0)
  else
    let s := min (scrollOffset / itemHeight) (itemsCount - 1)
    let e := min ((scrollOffset + viewHeight + itemHeight - 1) / itemHeight) (itemsCount - 1)
    (s, max s e)

theorem virtualization_viewport_range_valid (scroll viewH itemH count : Nat) (hCount : count > 0) :
    let (s, e) := virtualViewportRange scroll viewH itemH count
    s ≤ e ∧ e < count := by
  unfold virtualViewportRange
  dsimp only
  split
  · omega
  · dsimp only; omega

end ProGpuLean.Src.ProGPUVirtualization.Root
