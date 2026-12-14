/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.Direct2D
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.Direct2D

inductive D2dPixelFormat | alpha8 | premulBgra8 | premulRgba8 | straightBgra8 | straightRgba8
  deriving DecidableEq, Repr

def D2dPixelFormat.isStraight : D2dPixelFormat → Bool
  | .straightBgra8 | .straightRgba8 => true
  | _ => false

theorem d2d_lock_storage_format_partition_and_gen_mono (fmt : D2dPixelFormat) (gen : Nat)
    (hgen : 1 ≤ gen) :
    (fmt.isStraight = true ↔ fmt = .straightBgra8 ∨ fmt = .straightRgba8) ∧
    gen < gen + 1 ∧ 1 ≤ gen + 1 := by
  refine ⟨?_, by omega, by omega⟩
  cases fmt <;> simp [D2dPixelFormat.isStraight]

end ProGpuLean.Src.ProGPURust.NativeScene.Direct2D
