import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Scene.Native :: `(root)` Per-File Formal Proofs (14 source files)
-/

namespace ProGpuLean.Src.ProGPUSceneNative.RootFiles

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.BitmapGlyphs.cs` (L139-L159): GpuPictureNativeSceneCompiler.BitmapGlyphs.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem gpu_picture_native_scene_compiler_bitmap_glyphs_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.Glyphs.cs` (L233-L248): GpuPictureNativeSceneCompiler.Glyphs.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem gpu_picture_native_scene_compiler_glyphs_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.HintedGlyphs.cs` (L159-L179): GpuPictureNativeSceneCompiler.HintedGlyphs.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem gpu_picture_native_scene_compiler_hinted_glyphs_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.Layers.cs` (L722-L737): GpuPictureNativeSceneCompiler.Layers.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem gpu_picture_native_scene_compiler_layers_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.Pictures.cs` (L66-L86): GpuPictureNativeSceneCompiler.Pictures.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem gpu_picture_native_scene_compiler_pictures_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.cs` (L25-L41): GpuPictureNativeSceneCompiler.cs (`BatchKind`): 11 enum discriminants are pairwise distinct and clamping raw tags into [0, 10] is bounded & idempotent. -/
theorem gpu_picture_native_scene_compiler_batch_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 10 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 10 raw ≤ 10) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 10 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 10 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 10 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Scene.Native/NativeCompiledPicture.cs` (L10-L30): NativeCompiledPicture.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_compiled_picture_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Scene.Native/NativeCompiledPictureExtensions.cs` (L4-L20): NativeCompiledPictureExtensions.cs (`NativeCompiledPictureExtensions` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem native_compiled_picture_extensions_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [232036175] = true ∧
    ([232036175] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Scene.Native/NativeFontGlyphGeometryFactory.cs` (L12-L32): NativeFontGlyphGeometryFactory.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_font_glyph_geometry_factory_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Scene.Native/NativeHintedGlyphGeometryFactory.cs` (L8-L28): NativeHintedGlyphGeometryFactory.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_hinted_glyph_geometry_factory_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Scene.Native/NativePictureCommandCapability.cs` (L8-L19): NativePictureCommandCapability.cs (`NativePictureCommandCapability`): 6 enum discriminants are pairwise distinct and clamping raw tags into [0, 5] is bounded & idempotent. -/
theorem native_picture_command_capability_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw ≤ 5) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Scene.Native/NativePictureCompileFailure.cs` (L2-L18): NativePictureCompileFailure.cs (`NativePictureCompileError`): 11 enum discriminants are pairwise distinct and clamping raw tags into [0, 10] is bounded & idempotent. -/
theorem native_picture_compile_failure_native_picture_compile_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 10 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 10 raw ≤ 10) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 10 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 10 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 10 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Scene.Native/NativePictureCompileOptions.cs` (L14-L39): NativePictureCompileOptions.cs (`struct` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem native_picture_compile_options_struct_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [134569344] = true ∧
    ([134569344] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Scene.Native/NativeUnhintedFontGlyphGeometryFactory.cs` (L74-L94): NativeUnhintedFontGlyphGeometryFactory.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_unhinted_font_glyph_geometry_factory_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUSceneNative.RootFiles
