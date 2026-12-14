import ProGpuLean.Core.Models.AbiLayout
import ProGpuLean.Core.Models.SceneGraphAndCompositor
import ProGpuLean.Src.ProGPURust.NativeScene.EnginePart01

/-!
  # ProGpuLean.Src.ProGPUNative.Backend.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Backend.Root
open ProGpuLean.Core.Models.AbiLayout
open ProGpuLean.Core.Models.SceneGraphAndCompositor
open ProGpuLean.Src.ProGPURust.NativeScene.EnginePart01

/-- Every field in a laid-out struct begins at or after the previous field's end (zero overlap!). -/
def FieldsNonOverlapping (startOff : Nat) : List LaidOutField → Prop
  | [] => True
  | f :: rest => startOff ≤ f.offset ∧ FieldsNonOverlapping (f.offset + f.size) rest

private theorem layout_fields_aux_non_overlapping (offset maxAlign : Nat) (fs : List FieldSpec)
    (hpos : ∀ f ∈ fs, f.ty.alignOf > 0) :
    FieldsNonOverlapping offset (layoutFieldsAux offset maxAlign fs).1 := by
  induction fs generalizing offset maxAlign with
  | nil => simp [layoutFieldsAux, FieldsNonOverlapping]
  | cons f rest ih =>
    simp only [layoutFieldsAux, FieldsNonOverlapping]
    have ha : f.ty.alignOf > 0 := hpos f (List.mem_cons_self _ _)
    refine ⟨round_up_ge f.ty.alignOf offset ha, ?_⟩
    exact ih (roundUp f.ty.alignOf offset + f.ty.sizeOf) (max maxAlign f.ty.alignOf)
      (fun g hg => hpos g (List.mem_cons_of_mem _ hg))

private theorem layout_fields_aux_size_dvd (offset maxAlign : Nat) (fs : List FieldSpec)
    (hm : maxAlign > 0) :
    let (_, finAlign, finSize) := layoutFieldsAux offset maxAlign fs
    finAlign > 0 ∧ finAlign ∣ finSize := by
  induction fs generalizing offset maxAlign with
  | nil =>
    simp only [layoutFieldsAux]
    exact ⟨hm, round_up_dvd maxAlign offset hm⟩
  | cons f rest ih =>
    simp only [layoutFieldsAux]
    have hm' : max maxAlign f.ty.alignOf > 0 := by omega
    exact ih (roundUp f.ty.alignOf offset + f.ty.sizeOf) (max maxAlign f.ty.alignOf) hm'

/-- **Universal GPU Struct Layout Non-Overlap Theorem**:
    For ANY struct whose field types have positive alignment, `layoutStruct` assigns
    strictly non-overlapping byte intervals! -/
theorem layout_struct_non_overlapping (fs : List FieldSpec)
    (hpos : ∀ f ∈ fs, f.ty.alignOf > 0) :
    FieldsNonOverlapping 0 (layoutStruct fs).fields :=
  layout_fields_aux_non_overlapping 0 1 fs hpos

/-- **Universal GPU Struct Size Alignment Theorem**:
    `layoutStruct.size` is ALWAYS divisible by `layoutStruct.align`! -/
theorem layout_struct_size_aligned (fs : List FieldSpec) :
    (layoutStruct fs).align ∣ (layoutStruct fs).size :=
  (layout_fields_aux_size_dvd 0 1 fs (by omega)).2



/-- Whenever `calcBufferCapacity` succeeds, `required ≤ cap ≤ maximum` (prevents under-allocation OOB!). -/
theorem buffer_capacity_encloses_required (current required initial maximum cap : Nat)
    (h : calcBufferCapacity current required initial maximum = some cap) :
    required ≤ cap ∧ cap ≤ maximum := by
  unfold calcBufferCapacity at h
  dsimp only at h
  split at h
  · contradiction
  · split at h
    · injection h with hEq; omega
    · split at h
      · injection h with hEq; omega
      · injection h with hEq
        rw [← hEq]
        split <;> omega

end ProGpuLean.Src.ProGPUNative.Backend.Root
