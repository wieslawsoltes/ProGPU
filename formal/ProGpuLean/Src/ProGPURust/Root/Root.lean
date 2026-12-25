import ProGpuLean.Core.Models.GeometryPathAndRayTracing
import ProGpuLean.Core.Models.RasterAndBatching
import ProGpuLean.Src.ProGPURust.Mask.Root

/-!
  # ProGpuLean.Src.ProGPURust.Root.Root
-/

namespace ProGpuLean.Src.ProGPURust.Root.Root
open ProGpuLean.Core.Models.GeometryPathAndRayTracing
open ProGpuLean.Core.Models.RasterAndBatching
open ProGpuLean.Src.ProGPURust.Mask.Root

/-- Auxiliary hit-test page offsets `(nodesOff, idxOff, segOff, totalAux)` are monotonically ordered and 16B-aligned. -/
def hitPageLayout (prims nodes primIdx segs : Nat) : Nat × Nat × Nat × Nat :=
  let nodesOff := align16 (prims * 112)
  let idxOff := align16 (nodesOff + nodes * 32)
  let segOff := align16 (idxOff + primIdx * 4)
  let totalAux := align16 (segOff + segs * 48)
  (nodesOff, idxOff, segOff, totalAux)

theorem hit_page_layout_non_overlapping (prims nodes primIdx segs : Nat) :
    let (nOff, iOff, sOff, tot) := hitPageLayout prims nodes primIdx segs
    prims * 112 ≤ nOff ∧
    nOff + nodes * 32 ≤ iOff ∧
    iOff + primIdx * 4 ≤ sOff ∧
    sOff + segs * 48 ≤ tot ∧
    nOff % 16 = 0 ∧ iOff % 16 = 0 ∧ sOff % 16 = 0 ∧ tot % 16 = 0 := by
  dsimp only [hitPageLayout]
  have h1 := align16_multiple_and_ge (prims * 112)
  have h2 := align16_multiple_and_ge (align16 (prims * 112) + nodes * 32)
  have h3 := align16_multiple_and_ge (align16 (align16 (prims * 112) + nodes * 32) + primIdx * 4)
  have h4 := align16_multiple_and_ge (align16 (align16 (align16 (prims * 112) + nodes * 32) + primIdx * 4) + segs * 48)
  omega

/-- Canvas `save_count = savedDepth + 1` is always `≥ 1`, and `restore` at base is a safe no-op. -/
def canvasSaveCount (savedDepth : Nat) : Nat := savedDepth + 1

def canvasRestore (savedDepth : Nat) : Nat := savedDepth - 1

def canvasRestoreToCount (savedDepth target : Nat) : Nat :=
  let clamped := max target 1
  if clamped - 1 < savedDepth then clamped - 1 else savedDepth

theorem canvas_save_restore_roundtrip (d : Nat) :
    canvasRestore (d + 1) = d ∧ canvasSaveCount (canvasRestore 0) = 1 := by
  simp [canvasRestore, canvasSaveCount]

theorem canvas_restore_to_count_never_underflows (d target : Nat) :
    canvasSaveCount (canvasRestoreToCount d target) ≥ 1 ∧
    canvasRestoreToCount d target ≤ d := by
  unfold canvasSaveCount canvasRestoreToCount
  dsimp only
  split <;> omega



def pictureArchiveCurrentVersion : Nat := 10

def pictureArchiveMinCommandBytes : Nat := 136

def pictureArchiveMaxBytes : Nat := 256 * 1024 * 1024

/-- Pre-allocation command count check (`count * 136 ≤ remaining`) bounds allocated commands cleanly. -/
theorem picture_archive_command_count_bounded (count remaining : Nat)
    (hRem : remaining ≤ pictureArchiveMaxBytes)
    (hGuard : count * pictureArchiveMinCommandBytes ≤ remaining) :
    count ≤ pictureArchiveMaxBytes / pictureArchiveMinCommandBytes := by
  unfold pictureArchiveMaxBytes pictureArchiveMinCommandBytes at *
  omega



/-- Source slot: `3` represents the original input texture; `0, 1, 2` are scratch ping-pong slots. -/
structure EffectStepSlots where
  source     : Nat
  horizontal : Nat
  vertical   : Nat
  output     : Nat
  deriving DecidableEq, Repr

/-- Exact 3-slot effect planner from `effects.rs` & `progpu_native_effect_plan.cpp`.
    `source` is `3` (input) or `0/1/2` (previous output). -/
def planEffectStep (source : Nat) (isShadow : Bool) : EffectStepSlots :=
  let horiz := if source == 0 then 1 else 0
  let vert :=
    if !isShadow then
      if horiz == 0 then 1 else 0
    else
      if source != 0 && horiz != 0 then 0
      else if source != 1 && horiz != 1 then 1
      else 2
  let out := if isShadow then horiz else vert
  ⟨source, horiz, vert, out⟩

/-- **Zero Texture Hazard Theorem (Blur & DropShadow)**:
    For every valid source slot `0..=3`, the horizontal pass never aliases `source`,
    the vertical pass never aliases `horizontal`, and for drop shadows `vertical`
    aliases neither `source` nor `horizontal` so the composite read/write is hazard-free. -/
theorem effect_ping_pong_hazard_free (source : Nat) (hSrc : source ≤ 3) (isShadow : Bool) :
    let step := planEffectStep source isShadow
    step.horizontal ≠ step.source ∧
    step.vertical ≠ step.horizontal ∧
    (isShadow = true → step.vertical ≠ step.source ∧ step.output = step.horizontal) ∧
    step.output < 3 := by
  cases isShadow <;> (
    have hCases : source = 0 ∨ source = 1 ∨ source = 2 ∨ source = 3 := by omega
    rcases hCases with rfl | rfl | rfl | rfl <;> decide)



def Affine2D.identity : Affine2D := ⟨1, 0, 0, 1, 0, 0⟩

theorem affine_mul_identity_left (a : Affine2D) : Affine2D.mul Affine2D.identity a = a := by
  cases a; simp [Affine2D.mul, Affine2D.identity]

theorem affine_mul_identity_right (a : Affine2D) : Affine2D.mul a Affine2D.identity = a := by
  cases a; simp [Affine2D.mul, Affine2D.identity]

/-- Rust `progpu::renderer::rank_device_type` parity (0=Cpu, 1=Other, 2=VirtualGpu,
    3=IntegratedGpu, 4=DiscreteGpu) guaranteeing `DiscreteGpu > IntegratedGpu > VirtualGpu > Other > Cpu`. -/
def rustDeviceTypeRank : Nat → Nat
  | 4 => 4
  | 3 => 3
  | 2 => 2
  | 1 => 1
  | _ => 0

theorem rust_adapter_policy_hardware_precedence_and_telemetry :
    rustDeviceTypeRank 4 > rustDeviceTypeRank 3 ∧
    rustDeviceTypeRank 3 > rustDeviceTypeRank 2 ∧
    rustDeviceTypeRank 2 > rustDeviceTypeRank 1 ∧
    rustDeviceTypeRank 1 > rustDeviceTypeRank 0 := by
  decide

end ProGpuLean.Src.ProGPURust.Root.Root
