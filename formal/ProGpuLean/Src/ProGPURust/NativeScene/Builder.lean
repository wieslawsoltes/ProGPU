import ProGpuLean.Core.Models.SceneGraphAndCompositor

/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.Builder
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.Builder
open ProGpuLean.Core.Models.SceneGraphAndCompositor

/-- Any accepted layer push preserves both stack depth (`≤ 64`) and byte budget (`≤ 256 MiB`). -/
theorem scene_builder_push_layer_preserves_bounds (s s' : BuilderStack) (bytes : Nat)
    (hPush : s.pushLayer bytes = some s') :
    s'.scopes.length ≤ sceneMaxStackDepth ∧ s'.currentBytes ≤ sceneMaxLayerBytes := by
  unfold BuilderStack.pushLayer at hPush
  split at hPush
  · rename_i hCond
    cases hPush
    simp only [List.length_cons]
    omega
  · contradiction

end ProGpuLean.Src.ProGPURust.NativeScene.Builder
