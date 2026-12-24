/-!
  # ProGpuLean.Src.ProGPURust.NativeGeometry.RootPart01
-/

namespace ProGpuLean.Src.ProGPURust.NativeGeometry.RootPart01

-- 14. src/ProGPU.Rust/src/native_geometry (`rectangle_boolean.rs:L58-81`)
theorem rust_native_geometry_two_rect_grid_bounds (w h : Nat)
    (hw : w ≤ 3) (hh : h ≤ 3) :
    w * h ≤ 9 ∧ 4 * (w * h) ≤ 36 := by
  have hp : w * h ≤ 9 := Nat.mul_le_mul hw hh
  omega

end ProGpuLean.Src.ProGPURust.NativeGeometry.RootPart01
