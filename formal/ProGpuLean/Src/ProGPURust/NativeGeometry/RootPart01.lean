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

/-- Rust dash subsegment parameter validation (`query/stroke/dash.rs`, `semantic_stroke/curve_dash.rs`):
    admits any strictly increasing clamped span `from < to` so resolved zero-length dashes on
    long segments are preserved rather than dropped by a fixed parameter epsilon. -/
def rustDashSubsegmentParamsValid (fromP toP : Nat) : Bool :=
  fromP < toP

theorem rust_native_geometry_dash_subsegment_strict_order (fromP toP : Nat) :
    rustDashSubsegmentParamsValid fromP toP = true ↔ fromP < toP := by
  unfold rustDashSubsegmentParamsValid
  simp

end ProGpuLean.Src.ProGPURust.NativeGeometry.RootPart01
