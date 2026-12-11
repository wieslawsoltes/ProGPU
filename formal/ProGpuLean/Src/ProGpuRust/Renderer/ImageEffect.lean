/-!
  # ProGpuLean.Src.ProGpuRust.Renderer.ImageEffect
-/

namespace ProGpuLean.Renderer.ImageEffect

theorem image_effect_cache_ttl_hierarchy_120_lt_240 (frame lastUsed : Nat)
    (htex : frame - lastUsed ≤ 120) :
    frame - lastUsed ≤ 240 ∧ 120 < 240 := by
  omega

end ProGpuLean.Renderer.ImageEffect
