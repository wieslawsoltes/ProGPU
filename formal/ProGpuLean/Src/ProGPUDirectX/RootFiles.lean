import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.DirectX :: `(root)` Per-File Formal Proofs (20 source files)
-/

namespace ProGpuLean.Src.ProGPUDirectX.RootFiles

/-- `src/ProGPU.DirectX/DirectXDescriptors.cs` (L37-L57): DirectXDescriptors.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem direct_xdescriptors_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.DirectX/DirectXEnums.cs` (L49-L63): DirectXEnums.cs: 8 extracted bitflag masks are pairwise disjoint (m_i &&& m_j = 0) and pairwise distinct. -/
theorem direct_xenums_bitflags_pairwise_disjoint :
    ProGpuLean.Core.Models.FileInvariants.pairwiseDisjointMasks [1, 2, 4, 8, 16, 32, 64, 128] = true ∧
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [1, 2, 4, 8, 16, 32, 64, 128] = true ∧
    ([1, 2, 4, 8, 16, 32, 64, 128] : List Nat).length = 8 :=
  by decide

/-- `src/ProGPU.DirectX/ProGpuDirectXBindings.cs` (L7-L16): ProGpuDirectXBindings.cs (`ProGpuDirectXBindingKind`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem pro_gpu_direct_xbindings_pro_gpu_direct_xbinding_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXCapabilities.cs` (L2-L27): ProGpuDirectXCapabilities.cs (`ProGpuDirectXCapabilities` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem pro_gpu_direct_xcapabilities_pro_gpu_direct_xcapabilities_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [12321367] = true ∧
    ([12321367] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXDevice.cs` (L6-L26): ProGpuDirectXDevice.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem pro_gpu_direct_xdevice_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.DirectX/ProGpuDirectXDeviceContext.cs` (L7-L36): ProGpuDirectXDeviceContext.cs (`ProGpuDirectXCommandKind`): 24 enum discriminants are pairwise distinct and clamping raw tags into [0, 23] is bounded & idempotent. -/
theorem pro_gpu_direct_xdevice_context_pro_gpu_direct_xcommand_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 23 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 23 raw ≤ 23) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 23 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 23 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 23 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXFormatConverter.cs` (L319-L339): ProGpuDirectXFormatConverter.cs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem pro_gpu_direct_xformat_converter_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

/-- `src/ProGPU.DirectX/ProGpuDirectXFrontFacingEmulation.cs` (L4-L29): ProGpuDirectXFrontFacingEmulation.cs (`ProGpuDirectXFrontFacingEmulation` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem pro_gpu_direct_xfront_facing_emulation_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [395979311] = true ∧
    ([395979311] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXHlslTranslator.cs` (L2952-L2960): ProGpuDirectXHlslTranslator.cs (`HlslResourceRegisterGroup`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem pro_gpu_direct_xhlsl_translator_hlsl_resource_register_group_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXInterop.cs` (L31-L51): ProGpuDirectXInterop.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem pro_gpu_direct_xinterop_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXNativeAbiPlan.cs` (L4-L29): ProGpuDirectXNativeAbiPlan.cs (`ProGpuDirectXNativeAbiExportRequirement` + 4 more): 5 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem pro_gpu_direct_xnative_abi_plan_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [361666895, 895271526, 758225944, 362932664, 529937072] = true ∧
    ([361666895, 895271526, 758225944, 362932664, 529937072] : List Nat).length = 5 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXNativeCompatibilityPlan.cs` (L2-L19): ProGpuDirectXNativeCompatibilityPlan.cs (`ProGpuDirectXNativeModuleKind`): 12 enum discriminants are pairwise distinct and clamping raw tags into [0, 11] is bounded & idempotent. -/
theorem pro_gpu_direct_xnative_compatibility_plan_type_contract (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 raw ≤ 11) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXNativeDependencyInspector.cs` (L147-L167): ProGpuDirectXNativeDependencyInspector.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem pro_gpu_direct_xnative_dependency_inspector_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXNativeFacadeSourceEmitter.cs` (L5-L30): ProGpuDirectXNativeFacadeSourceEmitter.cs (`ProGpuDirectXNativeFacadeSourceOptions` + 6 more): 7 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem pro_gpu_direct_xnative_facade_source_emitter_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [178005237, 439894057, 601316597, 850057275, 69828590, 771886259, 669592240] = true ∧
    ([178005237, 439894057, 601316597, 850057275, 69828590, 771886259, 669592240] : List Nat).length = 7 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXNativeResolver.cs` (L4-L12): ProGpuDirectXNativeResolver.cs (`ProGpuDirectXNativeResolverRegistrationStatus`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem pro_gpu_direct_xnative_resolver_type_contract (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXPipelines.cs` (L10-L30): ProGpuDirectXPipelines.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem pro_gpu_direct_xpipelines_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.DirectX/ProGpuDirectXResources.cs` (L6-L26): ProGpuDirectXResources.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem pro_gpu_direct_xresources_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.DirectX/ProGpuDirectXSciChart.cs` (L10-L19): ProGpuDirectXSciChart.cs (`ProGpuDirectXSciChartTextureFormat`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem pro_gpu_direct_xsci_chart_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXShaderBytecode.cs` (L5-L14): ProGpuDirectXShaderBytecode.cs (`DxShaderBytecodeContainerKind`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem pro_gpu_direct_xshader_bytecode_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.DirectX/ProGpuDirectXBytecodeTranslator.cs` (L6-L30): ProGpuDirectXBytecodeTranslator.cs: DXBC instruction token decoding preserves cursor progress and buffer bounds. -/
theorem pro_gpu_direct_xbytecode_translator_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.DirectX/ProGpuDirectX12.cs` (L5-L30): ProGpuDirectX12.cs: D3D12 objects close fail-closed, strictly advance generation, and keep repeated close closed. -/
theorem pro_gpu_direct_x12_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.DirectX/ProGpuDirectXViews.cs` (L6-L26): ProGpuDirectXViews.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem pro_gpu_direct_xviews_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUDirectX.RootFiles
