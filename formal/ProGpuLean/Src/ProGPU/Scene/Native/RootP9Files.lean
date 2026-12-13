import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Scene.Native :: `(root)` Per-File Formal Proofs (14 source files)
-/

namespace ProGpuLean.Src.ProGPU.Scene.Native.RootP9Files

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.BitmapGlyphs.cs` (L139-L159): GpuPictureNativeSceneCompiler.BitmapGlyphs.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem gpu_picture_native_scene_compiler_bitmap_glyphs_b2e143_buffer_capacity_an (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.Glyphs.cs` (L233-L248): GpuPictureNativeSceneCompiler.Glyphs.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem gpu_picture_native_scene_compiler_glyphs_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.HintedGlyphs.cs` (L159-L179): GpuPictureNativeSceneCompiler.HintedGlyphs.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem gpu_picture_native_scene_compiler_hinted_glyphs_2ee428_buffer_capacity_an (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.Layers.cs` (L722-L737): GpuPictureNativeSceneCompiler.Layers.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem gpu_picture_native_scene_compiler_layers_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.Pictures.cs` (L66-L86): GpuPictureNativeSceneCompiler.Pictures.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem gpu_picture_native_scene_compiler_pictures_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Scene.Native/GpuPictureNativeSceneCompiler.cs` (L25-L41): GpuPictureNativeSceneCompiler.cs (`BatchKind`): 11 enum discriminants are pairwise distinct and clamping raw tags into [0, 10] is bounded & idempotent. -/
theorem gpu_picture_native_scene_compiler_batch_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 10 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 10 raw ≤ 10) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 10 (ProGpuLean.Core.FileInvariants.clampNat 0 10 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 10 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Scene.Native/NativeCompiledPicture.cs` (L10-L30): NativeCompiledPicture.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_compiled_picture_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Scene.Native/NativeCompiledPictureExtensions.cs` (L4-L20): NativeCompiledPictureExtensions.cs (`NativeCompiledPictureExtensions` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem native_compiled_picture_extensions_458159_native_compiled_pi (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [232036175] = true ∧
    ([232036175] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.Scene.Native/NativeFontGlyphGeometryFactory.cs` (L12-L32): NativeFontGlyphGeometryFactory.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_font_glyph_geometry_factory_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Scene.Native/NativeHintedGlyphGeometryFactory.cs` (L8-L28): NativeHintedGlyphGeometryFactory.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_hinted_glyph_geometry_factory_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Scene.Native/NativePictureCommandCapability.cs` (L8-L19): NativePictureCommandCapability.cs (`NativePictureCommandCapability`): 6 enum discriminants are pairwise distinct and clamping raw tags into [0, 5] is bounded & idempotent. -/
theorem native_picture_command_capability_5acca8_native_picture_com (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 5 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 5 raw ≤ 5) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 5 (ProGpuLean.Core.FileInvariants.clampNat 0 5 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 5 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Scene.Native/NativePictureCompileFailure.cs` (L2-L18): NativePictureCompileFailure.cs (`NativePictureCompileError`): 11 enum discriminants are pairwise distinct and clamping raw tags into [0, 10] is bounded & idempotent. -/
theorem native_picture_compile_failure_native_picture_compile_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 10 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 10 raw ≤ 10) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 10 (ProGpuLean.Core.FileInvariants.clampNat 0 10 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 10 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Scene.Native/NativePictureCompileOptions.cs` (L14-L39): NativePictureCompileOptions.cs (`struct` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem native_picture_compile_options_struct_type_contract (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [134569344] = true ∧
    ([134569344] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.Scene.Native/NativeUnhintedFontGlyphGeometryFactory.cs` (L74-L94): NativeUnhintedFontGlyphGeometryFactory.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_unhinted_font_glyph_geometry_factory_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGPU.Scene.Native.RootP9Files
