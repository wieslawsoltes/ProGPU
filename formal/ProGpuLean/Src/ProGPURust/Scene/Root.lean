import ProGpuLean.Core.Models.SceneGraphAndCompositor

/-!
  # ProGpuLean.Src.ProGPURust.Scene.Root
-/

namespace ProGpuLean.Src.ProGPURust.Scene.Root
open ProGpuLean.Core.Models.SceneGraphAndCompositor

/-- Pushing a materialized layer and immediately popping restores the exact stack & byte budget. -/
theorem scene_builder_push_pop_layer_roundtrip (s s' : BuilderStack) (bytes : Nat)
    (hPush : s.pushLayer bytes = some s') :
    s'.pop = some s := by
  unfold BuilderStack.pushLayer at hPush
  split at hPush
  · cases hPush
    simp [BuilderStack.pop]
  · contradiction

end ProGpuLean.Src.ProGPURust.Scene.Root
