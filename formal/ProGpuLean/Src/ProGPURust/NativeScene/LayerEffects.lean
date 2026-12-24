/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.LayerEffects
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.LayerEffects

def LAYER_EFFECT_MAX_IMAGES : Nat := 4

theorem layer_effect_program_bindings_and_uniform_align16 (uniformSize imgCount : Nat)
    (huPos : 0 < uniformSize) (huAlign : uniformSize % 16 = 0)
    (himg : imgCount ≤ LAYER_EFFECT_MAX_IMAGES) :
    3 + imgCount ≤ 3 + LAYER_EFFECT_MAX_IMAGES ∧
    32 ≤ uniformSize + 16 ∧
    (uniformSize + 16) % 16 = 0 := by
  simp only [LAYER_EFFECT_MAX_IMAGES] at *
  omega

end ProGpuLean.Src.ProGPURust.NativeScene.LayerEffects
