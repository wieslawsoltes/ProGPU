/-!
  # ProGpuLean.Src.ProGPURust.Shader.Root
-/

namespace ProGpuLean.Src.ProGPURust.Shader.Root

/-- Telescoping partition of unity for clamped monotone gradient stops (`gradient.rs:L104`). -/
def gradWeightsSum (prev : Int) : List Int → Int
  | [] => 1000 - prev
  | t :: rest =>
    let cur := max prev (min 1000 t)
    (cur - prev) + gradWeightsSum cur rest

theorem rust_shader_gradient_weights_partition_of_unity (prev : Int) (stops : List Int) :
    prev + gradWeightsSum prev stops = 1000 := by
  induction stops generalizing prev with
  | nil => unfold gradWeightsSum; omega
  | cons t rest ih =>
    unfold gradWeightsSum
    dsimp only
    have hrec := ih (max prev (min 1000 t))
    omega

end ProGpuLean.Src.ProGPURust.Shader.Root
