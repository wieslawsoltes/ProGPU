import ProGpuLean.Core.AbiLayout

/-!
  # ProGpuLean.Shaders.BindGroupsAndDynamicOffsets

  Formal verification of ProGPU's GPU Bind-Group Contracts, Dynamic-Offset Uniform
  Buffer State Machine (commit `bf6620750`), and HLSL Distributed Workgroup Zero-Init:
  - `src/ProGPU.Rust/src/native_scene/engine/pipelines.rs` (`EngineLayouts::new`)
  - `src/ProGPU.Rust/src/native_scene/engine/mod.rs` (`mask_uniform_buf`, `mask_bg_gen`)
  - `src/ProGPU.Rust/src/native_scene/engine/atlas.rs` (`GlyphAtlas::flush` dynamic offset)
  - `eng/wgpu-hlsl/` (workgroup distributed zero-initialization partition)
-/

namespace ProGpuLean.Shaders

open ProGpuLean.Core

/-! ## 1. Dynamic-Offset Uniform Strides & Slot Disjointness (Commit `bf6620750`) -/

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
theorem slotOffset_aligned (idx structSize minAlign : Nat) :
    max minAlign 256 ∣ slotOffset idx structSize minAlign := by
  unfold slotOffset dynamicStride
  have hpos : max minAlign 256 > 0 := by omega
  have hdvd : max minAlign 256 ∣ roundUp (max minAlign 256) structSize := roundUp_dvd _ _ hpos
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
  have hge : structSize ≤ roundUp (max minAlign 256) structSize := roundUp_ge _ _ hpos
  generalize roundUp (max minAlign 256) structSize = stride at hge ⊢
  have hstep : i + 1 ≤ j := hij
  have hmul : (i + 1) * stride ≤ j * stride := Nat.mul_le_mul_right stride hstep
  have hadd : (i + 1) * stride = i * stride + stride := Nat.succ_mul i stride
  omega

/-! ## 2. Mid-Frame Growth & Cached Bind-Group Generation State Machine -/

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
theorem dynBuffer_flush_sound (s : DynBufferState) (newUsed : Nat)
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

/-! ## 3. `EngineLayouts` Bind-Group Binding Slot Uniqueness (`pipelines.rs:294-541`) -/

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

/-! ## 4. HLSL Distributed Workgroup Zero-Init Residue-Class Partition (`eng/wgpu-hlsl`) -/

/-- Exact thread linearization from `eng/wgpu-hlsl/README.md`:
    `tid(x, y, z) = x + W * (y + H * z)` for `x < W, y < H, z < D`. -/
def linearizeTid (W H x y z : Nat) : Nat :=
  x + W * (y + H * z)

/-- Inverse coordinate decoder from flat thread ID `tid < W * H * D`. -/
def delinearizeTid (W H tid : Nat) : Nat × Nat × Nat :=
  (tid % W, (tid / W) % H, (tid / W) / H)

/-- **Workgroup Thread Linearization Range Theorem**: `tid < W * H * D`. -/
theorem linearizeTid_lt (W H D x y z : Nat) (hx : x < W) (hy : y < H) (hz : z < D) :
    linearizeTid W H x y z < W * (H * D) := by
  unfold linearizeTid
  have h1 : y + H * z < H * D := by
    have hz1 : z + 1 ≤ D := hz
    have hmul : H * (z + 1) ≤ H * D := Nat.mul_le_mul_left H hz1
    have hdist : H * (z + 1) = H * z + H := Nat.mul_succ H z
    omega
  have h2 : (y + H * z) + 1 ≤ H * D := h1
  have hmul2 : W * ((y + H * z) + 1) ≤ W * (H * D) := Nat.mul_le_mul_left W h2
  have hdist2 : W * ((y + H * z) + 1) = W * (y + H * z) + W := Nat.mul_succ W (y + H * z)
  omega

/-- **Workgroup Thread Linearization Bijection Theorem**:
    `delinearizeTid W H (linearizeTid W H x y z) = (x, y, z)` (injective & exact inverse)! -/
theorem delinearize_linearize (W H x y z : Nat) (hx : x < W) (hy : y < H) :
    delinearizeTid W H (linearizeTid W H x y z) = (x, y, z) := by
  have hW : W > 0 := by omega
  have hH : H > 0 := by omega
  unfold delinearizeTid linearizeTid
  have hmod1 : (x + W * (y + H * z)) % W = x := by
    rw [Nat.add_mul_mod_self_left, Nat.mod_eq_of_lt hx]
  have hdiv1 : (x + W * (y + H * z)) / W = y + H * z := by
    rw [Nat.add_mul_div_left x (y + H * z) hW, Nat.div_eq_of_lt hx, Nat.zero_add]
  have hmod2 : (y + H * z) % H = y := by
    rw [Nat.add_mul_mod_self_left, Nat.mod_eq_of_lt hy]
  have hdiv2 : (y + H * z) / H = z := by
    rw [Nat.add_mul_div_left y z hH, Nat.div_eq_of_lt hy, Nat.zero_add]
  rw [hmod1, hdiv1, hmod2, hdiv2]

/-- **HLSL Strided Zero-Init Exact Partition Theorem (`eng/wgpu-hlsl`)**:
    For workgroup size `T > 0` and ANY array index `i`, there exists a **UNIQUE**
    thread `tid < T` and step `k` such that `i = tid + k * T`!
    Therefore every workgroup array element `0..N-1` is zero-initialized by **EXACTLY ONE**
    thread (zero data races, zero uninitialized elements)! -/
theorem hlsl_zero_init_exact_partition (T i : Nat) (hT : T > 0) :
    ∃ p : Nat × Nat, (p.1 < T ∧ p.1 + p.2 * T = i) ∧
      ∀ q : Nat × Nat, q.1 < T → q.1 + q.2 * T = i → q = p := by
  refine ⟨(i % T, i / T), ⟨Nat.mod_lt i hT, ?_⟩, ?_⟩
  · dsimp only
    have h := Nat.div_add_mod i T
    have hc : (i / T) * T = T * (i / T) := Nat.mul_comm _ _
    omega
  · rintro ⟨tid, k⟩ hlt heq
    have htid : tid = i % T := by
      rw [← heq, Nat.add_mul_mod_self_right, Nat.mod_eq_of_lt hlt]
    have hk : k = i / T := by
      rw [← heq, Nat.add_mul_div_right tid k hT, Nat.div_eq_of_lt hlt, Nat.zero_add]
    exact Prod.ext htid hk

end ProGpuLean.Shaders
