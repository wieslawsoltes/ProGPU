/-!
  # ProGpuLean.Src.ProGPURust.Renderer.Visual
-/

namespace ProGpuLean.Src.ProGPURust.Renderer.Visual

def pushMaskChain (stack : List Nat) (mask : Nat) (replace : Bool) : List Nat :=
  if replace then [mask] else stack ++ [mask]

theorem path_scope_mask_stack_nonempty_top_is_pushed (stack : List Nat) (mask : Nat) (replace : Bool) :
    1 ≤ (pushMaskChain stack mask replace).length ∧
    (pushMaskChain stack mask replace).getLast? = some mask := by
  unfold pushMaskChain
  cases replace
  · simp
  · simp

end ProGpuLean.Src.ProGPURust.Renderer.Visual
