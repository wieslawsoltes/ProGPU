/-!
  # ProGpuLean.Src.ProGPU.Compute.Root
-/

namespace ProGpuLean.Geometry

def wavefrontGridDim (extent : Nat) : Nat := (extent + 15) / 16

def wavefrontDispatch (items wgSize : Nat) : Nat := (items + wgSize - 1) / wgSize

/-- Wavefront 16×16 tile grid covers every pixel `[0, extent)` with `gridDim * 16 ≥ extent`. -/
theorem wavefront_tile_grid_covers (extent : Nat) :
    extent ≤ wavefrontGridDim extent * 16 ∧ wavefrontGridDim extent * 16 < extent + 16 := by
  unfold wavefrontGridDim
  omega

/-- Workgroup dispatch count covers every item whenever `wgSize > 0`. -/
theorem wavefront_dispatch_covers (items wgSize : Nat) (hWg : wgSize > 0) :
    items ≤ wavefrontDispatch items wgSize * wgSize := by
  unfold wavefrontDispatch
  have h := Nat.div_add_mod (items + wgSize - 1) wgSize
  have hm := Nat.mod_lt (items + wgSize - 1) hWg
  have hmul : wgSize * ((items + wgSize - 1) / wgSize) = ((items + wgSize - 1) / wgSize) * wgSize := Nat.mul_comm _ _
  omega

end ProGpuLean.Geometry

namespace ProGpuLean.Text

/-- OpenType `ItemVariationStore` NULL `ItemVariationData` offset guard
    (`GpuOpenTypeShapingPlan.cs:258`): offset `0` is NULL (unused outer index) and MUST be
    rejected before indexing into `store + dataRelative`. -/
def ivdOffsetValid (dataRelative storeLen : Nat) : Bool :=
  dataRelative ≠ 0 && dataRelative < storeLen

theorem ivd_null_offset_rejected (storeLen : Nat) :
    ivdOffsetValid 0 storeLen = false := by
  unfold ivdOffsetValid
  simp

structure LookupBinding where
  required : Bool
  isGlobal : Bool
  deriving Repr, DecidableEq

/-- Merging a new feature referencing the same OpenType `lookupIndex` MUST preserve
    `required = true` from any existing LangSys required feature. -/
def mergeLookupBinding (existing incoming : LookupBinding) : LookupBinding :=
  { required := existing.required || incoming.required
    isGlobal := existing.isGlobal || incoming.isGlobal }

theorem lookup_plan_preserves_required (existing incoming : LookupBinding)
    (hreq : existing.required = true) :
    (mergeLookupBinding existing incoming).required = true := by
  unfold mergeLookupBinding
  simp [hreq]

theorem lookup_plan_preserves_global (existing incoming : LookupBinding)
    (hglob : existing.isGlobal = true) :
    (mergeLookupBinding existing incoming).isGlobal = true := by
  unfold mergeLookupBinding
  simp [hglob]

end ProGpuLean.Text
