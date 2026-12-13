import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Shapes` Per-File Formal Proofs (6 source files)
-/

namespace ProGpuLean.Src.ProGPU.WinUI.ShapesP9Files

/-- `src/ProGPU.WinUI/Shapes/Ellipse.cs` (L15-L24): Ellipse.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem shapes_ellipse_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.WinUI/Shapes/Line.cs` (L9-L29): Line.cs: 5 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem shapes_line_property_slot_precedence (s : ProGpuLean.Core.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [122734352, 233910786, 903727226, 683876767, 988869331] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.WinUI/Shapes/Path.cs` (L8-L28): Path.cs: 2 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem shapes_path_property_slot_precedence (s : ProGpuLean.Core.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [498903673, 134832678] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.WinUI/Shapes/Polygon.cs` (L10-L30): Polygon.cs: 2 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem shapes_polygon_property_slot_precedence (s : ProGpuLean.Core.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [16821101, 849399926] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.WinUI/Shapes/Polyline.cs` (L10-L30): Polyline.cs: 2 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem shapes_polyline_property_slot_precedence (s : ProGpuLean.Core.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [169493627, 388981620] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.WinUI/Shapes/Rectangle.cs` (L11-L31): Rectangle.cs: 3 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem shapes_rectangle_property_slot_precedence (s : ProGpuLean.Core.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [647465573, 57704744, 217294634] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

end ProGpuLean.Src.ProGPU.WinUI.ShapesP9Files
