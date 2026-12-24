/-!
  # ProGpuLean.Src.ProGPUBackendNative.Root
-/

namespace ProGpuLean.Src.ProGPUBackendNative.Root

-- 9. src/ProGPU.Backend.Native (`NativeSceneTileComposite.cs:L27-34`)
def tileCompositeValid (addrU addrV r r0 r1 : Nat) (w h : Int) : Bool :=
  addrU ≤ 2 && addrV ≤ 2 && r == 0 && r0 == 0 && r1 == 0 && decide (0 < w) && decide (0 < h)

theorem backend_native_tile_composite_valid_iff (u v r r0 r1 : Nat) (w h : Int) :
    tileCompositeValid u v r r0 r1 w h = true ↔
      u ≤ 2 ∧ v ≤ 2 ∧ r = 0 ∧ r0 = 0 ∧ r1 = 0 ∧ 0 < w ∧ 0 < h := by
  unfold tileCompositeValid
  simp [and_assoc]

end ProGpuLean.Src.ProGPUBackendNative.Root
