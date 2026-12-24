/-!
  # ProGpuLean.Src.ProGPUWinUI.HotReload
-/

namespace ProGpuLean.Src.ProGPUWinUI.HotReload

def canonicalRoot (origMap : Nat → Option Nat) (t : Nat) : Nat :=
  match origMap t with
  | some root => root
  | none => t

theorem hot_reload_type_chain_confluent_to_latest (root mid latest : Nat)
    (hrm : root ≠ mid) (hrl : root ≠ latest) (_hml : mid ≠ latest) :
    let origMap (t : Nat) : Option Nat := if t == mid || t == latest then some root else none
    canonicalRoot origMap root = root ∧
    canonicalRoot origMap mid = root ∧
    canonicalRoot origMap latest = root := by
  dsimp [canonicalRoot]
  have h1 : (root == mid) = false := beq_false_of_ne hrm
  have h2 : (root == latest) = false := beq_false_of_ne hrl
  simp [h1, h2]

end ProGpuLean.Src.ProGPUWinUI.HotReload
