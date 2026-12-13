import ProGpuLean.Core.Models.SceneGraphAndCompositor

/-!
  # ProGpuLean.Src.ProGpuRust.Scene
-/

namespace ProGpuLean.Scene

def BuilderStack.pushTransform (s : BuilderStack) : Option BuilderStack :=
  if s.scopes.length < sceneMaxStackDepth then
    some { s with scopes := .transformClip :: s.scopes }
  else none

def BuilderStack.pop (s : BuilderStack) : Option BuilderStack :=
  match s.scopes with
  | [] => none
  | .transformClip :: rest => some { s with scopes := rest }
  | .materializedLayer b :: rest => some { scopes := rest, currentBytes := s.currentBytes - b }

/-- Pushing a materialized layer and immediately popping restores the exact stack & byte budget. -/
theorem scene_builder_push_pop_layer_roundtrip (s s' : BuilderStack) (bytes : Nat)
    (hPush : s.pushLayer bytes = some s') :
    s'.pop = some s := by
  unfold BuilderStack.pushLayer at hPush
  split at hPush
  · cases hPush
    simp [BuilderStack.pop]
  · contradiction

end ProGpuLean.Scene
