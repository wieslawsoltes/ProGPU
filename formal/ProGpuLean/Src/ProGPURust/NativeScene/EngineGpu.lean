/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.EngineGpu
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.EngineGpu

def MASK_STRIDE : Nat := 256
def MASK_SLOTS_PER_PAGE : Nat := 256
def MASK_PAGE_BYTES : Nat := MASK_STRIDE * MASK_SLOTS_PER_PAGE
def MASK_UNIFORM_BYTES : Nat := 96

theorem mask_slot_page_bijection_and_256_alignment (idx : Nat) :
    let page := idx / MASK_SLOTS_PER_PAGE
    let localSlot := idx % MASK_SLOTS_PER_PAGE
    let off := localSlot * MASK_STRIDE
    page * MASK_SLOTS_PER_PAGE + localSlot = idx ∧
    off % 256 = 0 ∧
    off + MASK_UNIFORM_BYTES < off + MASK_STRIDE ∧
    off + MASK_STRIDE ≤ MASK_PAGE_BYTES := by
  simp only [MASK_STRIDE, MASK_SLOTS_PER_PAGE, MASK_PAGE_BYTES, MASK_UNIFORM_BYTES]
  omega

end ProGpuLean.Src.ProGPURust.NativeScene.EngineGpu
