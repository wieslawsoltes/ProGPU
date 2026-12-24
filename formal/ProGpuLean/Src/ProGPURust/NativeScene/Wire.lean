/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.Wire
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.Wire

def layerMetricsU64Offsets : List Nat := [32, 40, 48, 72, 96, 104, 112, 136, 144, 192]

theorem wire_layer_metrics_200b_zero_padding_alignment :
    30 * 4 + 10 * 8 = 200 ∧
    200 % 8 = 0 ∧
    layerMetricsU64Offsets.length = 10 ∧
    layerMetricsU64Offsets.all (fun o => o % 8 == 0 && o + 8 ≤ 200) = true := by
  decide

end ProGpuLean.Src.ProGPURust.NativeScene.Wire
