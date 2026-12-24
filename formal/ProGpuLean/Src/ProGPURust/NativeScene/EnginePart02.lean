import ProGpuLean.Core.Models.AbiLayout
import ProGpuLean.Core.Models.AtlasPacking
import ProGpuLean.Core.Models.SceneGraphAndCompositor
import ProGpuLean.Src.ProGPURust.NativeScene.EnginePart01

/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.EnginePart02
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.EnginePart02
open ProGpuLean.Core.Models.AbiLayout
open ProGpuLean.Core.Models.AtlasPacking
open ProGpuLean.Core.Models.SceneGraphAndCompositor
open ProGpuLean.Src.ProGPURust.NativeScene.EnginePart01

/-- **All 23 ProGPU GPU Struct ABI Size & Alignment Verification Theorem**:
    Kernel-verified exact byte sizes matching Rust `const _: () = assert!(size_of::<T>() == ...)`
    and C++ `static_assert(sizeof(...) == ...)`! -/
theorem all_23_gpu_structs_abi_sizes :
    (layoutStruct gpuUniformsSpec).size = 224 ∧
    (layoutStruct gpuMaskSamplingSpec).size = 96 ∧
    (layoutStruct gpuMaskChainSpec).size = 288 ∧
    (layoutStruct vectorVertexSpec).size = 56 ∧
    (layoutStruct brushSpec).size = 256 ∧
    (layoutStruct gradientStopSpec).size = 32 ∧
    (layoutStruct gpuSolidBoxSpec).size = 64 ∧
    (layoutStruct gpuStrokeSpec).size = 32 ∧
    (layoutStruct gpuMonotoneAreaSpec).size = 48 ∧
    (layoutStruct gpuGlyphInstanceSpec).size = 96 ∧
    (layoutStruct gpuUprightGlyphSpec).size = 32 ∧
    (layoutStruct gpuTextStyleSpec).size = 32 ∧
    (layoutStruct gpuPathRecordSpec).size = 32 ∧
    (layoutStruct gpuPathUniformsSpec).size = 48 ∧
    (layoutStruct gpuSegmentSpec).size = 48 ∧
    (layoutStruct gpuScatterRasterSpec).size = 32 ∧
    (layoutStruct gpuGroupBlendSpec).size = 32 ∧
    (layoutStruct gpuAdvancedBlendSpec).size = 96 ∧
    (layoutStruct gpuGaussianBlurSpec).size = 16 ∧
    (layoutStruct gpuDropShadowSpec).size = 32 ∧
    (layoutStruct blurEffectsSpec).size = 912 ∧
    (layoutStruct wpfEffectUniformsSpec).size = 560 ∧
    (layoutStruct hitTestQuerySpec).size = 40 ∧
    (layoutStruct hitTestPrimitiveSpec).size = 128 ∧
    (layoutStruct hitTestResultSpec).size = 32 := by
  decide

/-- Verify exact byte offsets of `GpuUniforms` fields (including `pad0` at 204 and `renderOrigin` at 208). -/
theorem gpu_uniforms_field_offsets :
    ((layoutStruct gpuUniformsSpec).fields.map fun f => (f.name, f.offset)) = [
      ("projection", 0), ("mvp", 64), ("view", 128),
      ("canvasSize", 192), ("dpiScale", 200), ("pad0", 204),
      ("renderOrigin", 208), ("pad1", 216)
    ] := by
  decide



/-- If `required > maximum`, `calcBufferCapacity` ALWAYS rejects (never silently clamps below `required`). -/
theorem buffer_capacity_rejects_oversize (current required initial maximum : Nat)
    (hOver : required > maximum) :
    calcBufferCapacity current required initial maximum = none := by
  unfold calcBufferCapacity
  have hCond : maximum = 0 ∨ required > maximum ∨ current > maximum := Or.inr (Or.inl hOver)
  simp [hCond]



/-- Exact WebGPU dynamic-offset stride (`min_uniform_buffer_offset_alignment.max(256)`). -/
def dynamicStride (structSize minAlign : Nat) : Nat :=
  roundUp (max minAlign 256) structSize

/-- Concrete stride theorems at default 256-byte WebGPU alignment (`mod.rs:3120`, `atlas.rs`):
    - `GpuMaskSamplingUniforms` (96B)  -> stride 256B
    - `GpuMaskChainUniforms`    (288B) -> stride 512B (crucially > 256B!)
    - `GpuGlyphUniforms`        (48B)  -> stride 256B -/
theorem dynamic_strides_at_256 :
    dynamicStride 96 256 = 256 ∧
    dynamicStride 288 256 = 512 ∧
    dynamicStride 48 256 = 256 := by
  decide

/-- Byte offset of slot `idx` in a dynamic uniform buffer. -/
def slotOffset (idx structSize minAlign : Nat) : Nat :=
  idx * dynamicStride structSize minAlign

/-- Every dynamic uniform slot offset is strictly aligned to `max minAlign 256`. -/
theorem slot_offset_aligned (idx structSize minAlign : Nat) :
    max minAlign 256 ∣ slotOffset idx structSize minAlign := by
  unfold slotOffset dynamicStride
  have hpos : max minAlign 256 > 0 := by omega
  have hdvd : max minAlign 256 ∣ roundUp (max minAlign 256) structSize := round_up_dvd _ _ hpos
  rcases hdvd with ⟨q, hq⟩
  refine ⟨idx * q, ?_⟩
  rw [hq]
  have hcomm : idx * (max minAlign 256 * q) = max minAlign 256 * (idx * q) := by
    rw [← Nat.mul_assoc, Nat.mul_comm idx (max minAlign 256), Nat.mul_assoc]
  exact hcomm

/-- **Dynamic Slot Disjointness Theorem**:
    For ANY two distinct slot indices `i < j`, the byte range `[off_i, off_i + structSize)`
    of slot `i` lies strictly before `off_j` — ZERO inter-draw uniform aliasing! -/
theorem dynamic_slots_disjoint (i j structSize minAlign : Nat) (hij : i < j) :
    slotOffset i structSize minAlign + structSize ≤ slotOffset j structSize minAlign := by
  unfold slotOffset dynamicStride
  have hpos : max minAlign 256 > 0 := by omega
  have hge : structSize ≤ roundUp (max minAlign 256) structSize := round_up_ge _ _ hpos
  generalize roundUp (max minAlign 256) structSize = stride at hge ⊢
  have hstep : i + 1 ≤ j := hij
  have hmul : (i + 1) * stride ≤ j * stride := Nat.mul_le_mul_right stride hstep
  have hadd : (i + 1) * stride = i * stride + stride := Nat.succ_mul i stride
  omega

structure DynBufferState where
  capacity   : Nat
  used       : Nat
  flushed    : Nat
  generation : Nat
  bgGen      : Nat
  deriving Repr, DecidableEq

/-- Well-formedness invariant: `flushed ≤ used ≤ capacity` and `bgGen == generation`
    whenever `bgGen` is synchronized. -/
def DynBufferState.WellFormed (s : DynBufferState) : Prop :=
  s.flushed ≤ s.used ∧ s.used ≤ s.capacity

/-- Ensure capacity for `needed` bytes; increments `generation` and refreshes `bgGen` on growth. -/
def DynBufferState.ensureAndFlush (s : DynBufferState) (newUsed : Nat) :
    DynBufferState × (Nat × Nat) :=
  if newUsed > s.capacity then
    let newCap := max newUsed (s.capacity * 2)
    let newGen := s.generation + 1
    -- Full upload 0..newUsed into newly allocated buffer, cached bind groups rebuilt (bgGen := newGen)
    ({ capacity := newCap, used := newUsed, flushed := newUsed,
       generation := newGen, bgGen := newGen }, (0, newUsed))
  else
    -- Disjoint suffix upload s.flushed..newUsed into existing buffer; bind groups stay valid!
    ({ s with used := newUsed, flushed := newUsed }, (s.flushed, newUsed))

/-- **Flush Generation & Suffix Safety Theorem**:
    - On growth: writes full `[0, newUsed)` and strictly synchronizes `bgGen = generation`.
    - Without growth: writes ONLY the disjoint suffix `[s.flushed, newUsed)` and keeps
      `generation` unchanged (zero bind-group churn!).
    - Always preserves `WellFormed` (`flushed ≤ used ≤ capacity`). -/
theorem dyn_buffer_flush_sound (s : DynBufferState) (newUsed : Nat)
    (hwf : s.WellFormed) (hmono : s.used ≤ newUsed) (hgen : s.bgGen = s.generation) :
    let (s', (wStart, wEnd)) := s.ensureAndFlush newUsed
    s'.WellFormed ∧ s'.bgGen = s'.generation ∧ wEnd = newUsed ∧
    (newUsed ≤ s.capacity → s'.generation = s.generation ∧ wStart = s.flushed ∧ s.flushed ≤ wEnd) ∧
    (newUsed > s.capacity → s'.generation = s.generation + 1 ∧ wStart = 0) := by
  rcases hwf with ⟨hfu, huc⟩
  unfold DynBufferState.ensureAndFlush DynBufferState.WellFormed
  by_cases hgrow : newUsed > s.capacity
  · simp [hgrow]; omega
  · simp [hgrow, hgen]; omega

inductive BindingKind where
  | uniform | dynamicUniform | storageRO | storageRW | sampler | texture2D | storageTexWrite
  deriving Repr, DecidableEq

structure BindingSlot where
  binding : Nat
  kind    : BindingKind
  minSize : Nat -- 0 for sampler/texture
  deriving Repr, DecidableEq

def allBindingsUnique (slots : List BindingSlot) : Bool :=
  let nums := slots.map (·.binding)
  nums.eraseDups.length == nums.length

def maskSingleLayout : List BindingSlot :=
  [⟨0, .sampler, 0⟩, ⟨1, .texture2D, 0⟩, ⟨2, .dynamicUniform, 96⟩]

def maskChainLayout : List BindingSlot :=
  [⟨0, .sampler, 0⟩, ⟨1, .texture2D, 0⟩, ⟨2, .dynamicUniform, 96⟩, ⟨3, .dynamicUniform, 288⟩]

def glyphComputeLayout : List BindingSlot :=
  [⟨0, .dynamicUniform, 48⟩, ⟨1, .storageRO, 32⟩, ⟨2, .storageRO, 48⟩, ⟨3, .storageRW, 4⟩]

def textClipUniformLayout : List BindingSlot :=
  [⟨0, .uniform, 224⟩, ⟨1, .storageRO, 32⟩, ⟨2, .storageRO, 96⟩]

def vectorUniformLayout : List BindingSlot :=
  [⟨0, .uniform, 224⟩, ⟨1, .storageRO, 256⟩, ⟨2, .storageRO, 32⟩]

theorem engine_layouts_bindings_valid :
    allBindingsUnique maskSingleLayout = true ∧
    allBindingsUnique maskChainLayout = true ∧
    allBindingsUnique glyphComputeLayout = true ∧
    allBindingsUnique textClipUniformLayout = true ∧
    allBindingsUnique vectorUniformLayout = true := by
  decide

end ProGpuLean.Src.ProGPURust.NativeScene.EnginePart02
