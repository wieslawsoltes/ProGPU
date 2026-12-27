/-!
  # ProGpuLean.Src.ProGPUDirectX.Root
-/

namespace ProGpuLean.Src.ProGPUDirectX.Root

/-- DirectX native binding map (`ProGpuDirectXNativeBindingMap.cs`):
    `stage * 512 + kindBase + slot`, where `CBV=0 (<64), SRV=64 (<192), Sampler=256 (<64), UAV=320 (<192)`. -/
def dxKindBaseNat (kind : Nat) : Nat :=
  match kind with | 0 => 0 | 1 => 64 | 2 => 256 | _ => 320

def dxKindLimitNat (kind : Nat) : Nat :=
  match kind with | 0 => 64 | 1 => 192 | 2 => 64 | _ => 192

def dxNativeBindingNat (stage kind slot : Nat) : Nat :=
  stage * 512 + dxKindBaseNat kind + slot

/-- **DirectX Binding Map Injectivity Theorem**: distinct valid `(stage, kind, slot)` triples NEVER collide! -/
theorem directx_binding_map_injective (st1 k1 sl1 st2 k2 sl2 : Nat)
    (hk1 : k1 < 4) (hk2 : k2 < 4)
    (hs1 : sl1 < dxKindLimitNat k1) (hs2 : sl2 < dxKindLimitNat k2)
    (heq : dxNativeBindingNat st1 k1 sl1 = dxNativeBindingNat st2 k2 sl2) :
    st1 = st2 ∧ k1 = k2 ∧ sl1 = sl2 := by
  have hk1' : k1 = 0 ∨ k1 = 1 ∨ k1 = 2 ∨ k1 = 3 := by omega
  have hk2' : k2 = 0 ∨ k2 = 1 ∨ k2 = 2 ∨ k2 = 3 := by omega
  rcases hk1' with rfl | rfl | rfl | rfl <;> rcases hk2' with rfl | rfl | rfl | rfl <;>
    simp [dxNativeBindingNat, dxKindBaseNat, dxKindLimitNat] at hs1 hs2 heq <;> omega



/-- DirectX shader stage bases (`StageStride = 512`): VS=0, PS=512, GS=1024, CS=1536. -/
inductive DxStage
  | vs | ps | gs | cs
  deriving Repr, DecidableEq

def dxStageBase : DxStage → Nat
  | .vs => 0
  | .ps => 512
  | .gs => 1024
  | .cs => 1536

/-- DirectX resource kind bases: CBV=0 (`< 64`), SRV=64 (`< 192`), Sampler=256 (`< 64`), UAV=320 (`< 192`). -/
inductive DxKind
  | cbv | srv | sampler | uav
  deriving Repr, DecidableEq

def dxKindBase : DxKind → Nat
  | .cbv     => 0
  | .srv     => 64
  | .sampler => 256
  | .uav     => 320

def dxKindLimit : DxKind → Nat
  | .cbv     => 64
  | .srv     => 192
  | .sampler => 64
  | .uav     => 192

def dxNativeBinding (st : DxStage) (k : DxKind) (slot : Nat) : Nat :=
  dxStageBase st + dxKindBase k + slot

/-- **Exact Binding Values Verified Against `ProGPU.DirectX/Shaders/*.wgsl`**:
    - `PS CBV 0` (`HeatmapParams` / `ContourParams`) = `@binding(512)`
    - `PS SRV 0` (`SourceTexture` / `Heights`) = `@binding(576)`
    - `PS SRV 1` (`GradientTexture` / `ContourTexture`) = `@binding(577)`
    - `PS Sampler 0` (`SourceSampler`) = `@binding(768)`
    - `VS CBV 0` (`Camera`) = `@binding(0)` -/
theorem dx_shader_binding_slots_exact :
    dxNativeBinding .vs .cbv 0 = 0 ∧
    dxNativeBinding .ps .cbv 0 = 512 ∧
    dxNativeBinding .ps .srv 0 = 576 ∧
    dxNativeBinding .ps .srv 1 = 577 ∧
    dxNativeBinding .ps .sampler 0 = 768 := by decide

/-- **GLOBAL INJECTIVITY THEOREM (`ProGpuDirectXNativeBindingMap.cs:11-53`)**:
    Whenever every slot respects its kind limit (`slot < dxKindLimit k`), the DirectX-to-WGSL
    binding map is **globally injective** across ALL 4 shader stages × ALL 4 resource kinds! -/
theorem dx_native_binding_injective
    (st1 st2 : DxStage) (k1 k2 : DxKind) (s1 s2 : Nat)
    (hs1 : s1 < dxKindLimit k1) (hs2 : s2 < dxKindLimit k2)
    (heq : dxNativeBinding st1 k1 s1 = dxNativeBinding st2 k2 s2) :
    st1 = st2 ∧ k1 = k2 ∧ s1 = s2 := by
  unfold dxNativeBinding at heq
  cases st1 <;> cases st2 <;> cases k1 <;> cases k2 <;>
    simp only [dxStageBase, dxKindBase, dxKindLimit] at hs1 hs2 heq <;>
    first | (exact ⟨rfl, rfl, by omega⟩) | omega

/-- **Unchecked Overflow Counterexample**: without enforcing `slot < 64` for CBV,
    `CBV slot 64` collides directly with `SRV slot 0` (`@binding(64)`)! -/
theorem dx_native_binding_overflow_collides :
    dxNativeBinding .vs .cbv 64 = dxNativeBinding .vs .srv 0 := by decide

/-- Compact WebGPU binding layout (`CompactStageStride = 240`, `MaxWebGpuBindingsPerBindGroup = 1000`):
    keeps every stage × kind × slot strictly `< 1000` for Browser WebGPU and Dawn devices. -/
def dxCompactStageBase : DxStage → Nat
  | .vs => 0
  | .ps => 240
  | .gs => 480
  | .cs => 720

def dxCompactKindBase : DxKind → Nat
  | .cbv     => 0
  | .srv     => 32
  | .sampler => 128
  | .uav     => 160

def dxCompactKindLimit : DxKind → Nat
  | .cbv     => 32
  | .srv     => 96
  | .sampler => 32
  | .uav     => 80

def dxCompactBinding (st : DxStage) (k : DxKind) (slot : Nat) : Nat :=
  dxCompactStageBase st + dxCompactKindBase k + slot

/-- **Compact WebGPU Limit Theorem**: every valid `(stage, kind, slot)` maps strictly below
    WebGPU's 1000-binding limit (maximum valid index is `720 + 160 + 79 = 959 < 1000`). -/
theorem dx_compact_binding_under_webgpu_limit
    (st : DxStage) (k : DxKind) (slot : Nat)
    (hs : slot < dxCompactKindLimit k) :
    dxCompactBinding st k slot < 1000 := by
  unfold dxCompactBinding
  cases st <;> cases k <;>
    simp only [dxCompactStageBase, dxCompactKindBase, dxCompactKindLimit] at hs ⊢ <;> omega

/-- **Compact WebGPU Global Injectivity Theorem**: distinct valid `(stage, kind, slot)` triples
    NEVER collide under `DxBindingLayoutMode.CompactWebGpu`. -/
theorem dx_compact_binding_injective
    (st1 st2 : DxStage) (k1 k2 : DxKind) (s1 s2 : Nat)
    (hs1 : s1 < dxCompactKindLimit k1) (hs2 : s2 < dxCompactKindLimit k2)
    (heq : dxCompactBinding st1 k1 s1 = dxCompactBinding st2 k2 s2) :
    st1 = st2 ∧ k1 = k2 ∧ s1 = s2 := by
  unfold dxCompactBinding at heq
  cases st1 <;> cases st2 <;> cases k1 <;> cases k2 <;>
    simp only [dxCompactStageBase, dxCompactKindBase, dxCompactKindLimit] at hs1 hs2 heq <;>
    first | (exact ⟨rfl, rfl, by omega⟩) | omega

/-- Models `ProGpuDirectXDeviceContext.ClampScissorRect` along one axis. -/
def clampInt (v lo hi : Int) : Int :=
  if v < lo then lo else if v > hi then hi else v

def dxClampScissor1D (origin extent : Int) (target : Nat) : Nat × Nat :=
  let t : Int := target
  let left := clampInt origin 0 t
  let right := clampInt (origin + extent) left t
  (left.toNat, (right - left).toNat)

theorem dx_clamp_int_bounds (v lo hi : Int) (h : lo ≤ hi) :
    lo ≤ clampInt v lo hi ∧ clampInt v lo hi ≤ hi := by
  unfold clampInt
  split
  · omega
  · split <;> omega

/-- **WebGPU Scissor Bounds Safety Theorem**: for arbitrary signed origin/extent (including negative
    origins or extents exceeding the render target), `ClampScissorRect` ALWAYS guarantees
    `x + width ≤ target`. -/
theorem dx_scissor_clamp_within_target (origin extent : Int) (target : Nat) :
    let res := dxClampScissor1D origin extent target
    res.1 + res.2 ≤ target := by
  dsimp only [dxClampScissor1D]
  have h1 := dx_clamp_int_bounds origin 0 (target : Int) (by omega)
  have h2 := dx_clamp_int_bounds (origin + extent) (clampInt origin 0 (target : Int)) (target : Int) h1.2
  omega

/-- Models depth-only stencil load/store policy in `ExecuteGpuBackedClearDepthStencilCommand`. -/
def dxStencilReadOnly (hasStencil : Bool) : Bool := !hasStencil

theorem dx_depth_only_stencil_readonly :
    dxStencilReadOnly false = true ∧ dxStencilReadOnly true = false := by decide

/-- Binary signature parameter stride (`ISGN`/`OSGN`/`PCSG`=24, `OSG5`=28, `ISG1`/`OSG1`/`PSG1`=32)
    and `RDEF` resource binding stride (SM4/5.0=32, SM5.1 `RD11`=40). -/
def dxSignatureEntryStride (hasStream hasMinPrecision : Bool) : Nat :=
  match hasStream, hasMinPrecision with
  | true, true => 32
  | true, false => 28
  | _, _ => 24

def dxRdefEntryStride (isSm51 : Bool) : Nat :=
  if isSm51 then 40 else 32

theorem dx_signature_entry_stride_exact :
    dxSignatureEntryStride false false = 24 ∧
    dxSignatureEntryStride true false = 28 ∧
    dxSignatureEntryStride true true = 32 ∧
    dxRdefEntryStride false = 32 ∧
    dxRdefEntryStride true = 40 := by decide

/-- **DXBC Token Stream Progress Theorem (`ProGpuDirectXBytecodeTranslator.cs`)**:
    every validated SM4/SM5 instruction token (`instLen ≥ 1`, `cursor + instLen ≤ total`)
    strictly advances the decoder cursor while remaining within the declared dword buffer. -/
theorem dx_dxbc_token_cursor_progress (cursor instLen total : Nat)
    (hlen : instLen ≥ 1) (hbound : cursor + instLen ≤ total) :
    cursor < cursor + instLen ∧ cursor + instLen ≤ total := by
  omega

/-- **Direct3D 12 Fence Monotonicity Theorem (`ProGpuDirectX12.cs`)**:
    signaling a fence with `sig` updates completed value to `max cur sig`, which is never
    less than the previous value or the signaled value, and preserves wait satisfaction. -/
def dx12FenceAdvance (cur sig : Nat) : Nat :=
  if sig > cur then sig else cur

theorem dx12_fence_signal_monotonic (cur sig target : Nat) (hwait : cur ≥ target) :
    dx12FenceAdvance cur sig ≥ cur ∧
    dx12FenceAdvance cur sig ≥ sig ∧
    dx12FenceAdvance cur sig ≥ target := by
  unfold dx12FenceAdvance
  split <;> omega

end ProGpuLean.Src.ProGPUDirectX.Root
