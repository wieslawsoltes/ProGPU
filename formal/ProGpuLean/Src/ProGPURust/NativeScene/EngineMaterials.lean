/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.EngineMaterials
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.EngineMaterials

def SCENE_MAX_BRUSHES : Nat := 1048576
def SCENE_MAX_STOPS : Nat := 65536

theorem brush_and_stop_capacity_24bit_guard (brushLen stopsLen count : Nat)
    (hb : brushLen ≤ SCENE_MAX_BRUSHES ∧ brushLen < 16777216)
    (_hs1 : 1 ≤ stopsLen) (hs2 : stopsLen - 1 ≤ SCENE_MAX_STOPS)
    (hc : count ≤ SCENE_MAX_STOPS - (stopsLen - 1)) :
    brushLen < 16777216 ∧ (stopsLen - 1) + count ≤ SCENE_MAX_STOPS := by
  simp only [SCENE_MAX_BRUSHES, SCENE_MAX_STOPS] at *
  omega

end ProGpuLean.Src.ProGPURust.NativeScene.EngineMaterials
