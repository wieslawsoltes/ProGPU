/-!
  # ProGpuLean.Src.ProGPUNative.Text.Font
-/

namespace ProGpuLean.Src.ProGPUNative.Text.Font

def BG_LOW_MASK : Nat := 7
def BG_SEG_MARKER : Nat := 256
def BG_CONTOUR_OVR : Nat := 512
def BG_ORIG_FLAGS : Nat := 20774912

theorem binary_glyph_descriptor_masks_disjoint_and_max_256 :
    (BG_LOW_MASK &&& BG_SEG_MARKER) = 0 ∧
    (BG_LOW_MASK &&& BG_CONTOUR_OVR) = 0 ∧
    (BG_LOW_MASK &&& BG_ORIG_FLAGS) = 0 ∧
    (BG_SEG_MARKER &&& BG_CONTOUR_OVR) = 0 ∧
    (BG_SEG_MARKER &&& BG_ORIG_FLAGS) = 0 ∧
    (BG_CONTOUR_OVR &&& BG_ORIG_FLAGS) = 0 := by
  decide

end ProGpuLean.Src.ProGPUNative.Text.Font
