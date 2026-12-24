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

end ProGpuLean.Src.ProGPUDirectX.Root
