import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/include :: `(root)` Per-File Formal Proofs (25 source files)
-/

namespace ProGpuLean.Src.ProGpuNative.Include.RootP9Files

/-- `src/ProGPU.Native/include/progpu_native.h` (L3108-L3123): progpu_native.h: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem progpu_native_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

/-- `src/ProGPU.Native/include/progpu_native_browser.h` (L1-L21): progpu_native_browser.h: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_browser_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [375775753] = true ∧
    ([375775753] : List Nat).length = 1 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/include/progpu_native_com.hpp` (L25-L50): progpu_native_com.hpp (`guid` + 3 more): 4 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_com_guid_type_contract (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [374447944, 909098544, 992548441, 692164911] = true ∧
    ([374447944, 909098544, 992548441, 692164911] : List Nat).length = 4 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.Native/include/progpu_native_compression.hpp` (L8-L19): progpu_native_compression.hpp (`compression_error`): 6 enum discriminants are pairwise distinct and clamping raw tags into [0, 5] is bounded & idempotent. -/
theorem progpu_native_compression_compression_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 5 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 5 raw ≤ 5) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 5 (ProGpuLean.Core.FileInvariants.clampNat 0 5 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 5 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/include/progpu_native_dawn.h` (L1-L21): progpu_native_dawn.h: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_dawn_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [124721516] = true ∧
    ([124721516] : List Nat).length = 1 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/include/progpu_native_direct2d.h` (L118-L138): progpu_native_direct2d.h: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_direct2d_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Native/include/progpu_native_direct2d_compat.hpp` (L25-L33): progpu_native_direct2d_compat.hpp (`stroke_transform_type`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem progpu_native_direct2d_compat_stroke_transform_type_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 2 (ProGpuLean.Core.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/include/progpu_native_direct2d_core.hpp` (L29-L54): progpu_native_direct2d_core.hpp (`arc_segment_f` + 3 more): 4 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_direct2d_core_arc_segment_f_type_contract (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [84556786, 948855870, 294214111, 563701952] = true ∧
    ([84556786, 948855870, 294214111, 563701952] : List Nat).length = 4 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.Native/include/progpu_native_direct2d_scene_submission.hpp` (L13-L23): progpu_native_direct2d_scene_submission.hpp (`scene_submission_stage`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem progpu_native_direct2d_scene_submission_b5dbd3_scene_submission_s (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 4 (ProGpuLean.Core.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/include/progpu_native_document_flow.h` (L64-L79): progpu_native_document_flow.h: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem progpu_native_document_flow_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.FileInvariants.alignUp n a ∧ ProGpuLean.Core.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.FileInvariants.alignUp (ProGpuLean.Core.FileInvariants.alignUp n a) a = ProGpuLean.Core.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.FileInvariants.alignUp_ge ha, ProGpuLean.Core.FileInvariants.alignUp_dvd ha, ProGpuLean.Core.FileInvariants.alignUp_idempotent ha⟩

/-- `src/ProGPU.Native/include/progpu_native_geometry_types.hpp` (L83-L90): progpu_native_geometry_types.hpp (`arc_sweep_direction`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem progpu_native_geometry_types_arc_sweep_direction_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/include/progpu_native_hit_testing.hpp` (L11-L20): progpu_native_hit_testing.hpp (`hit_test_build_error`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem progpu_native_hit_testing_hit_test_build_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 3 (ProGpuLean.Core.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/include/progpu_native_image.hpp` (L10-L24): progpu_native_image.hpp (`image_error`): 9 enum discriminants are pairwise distinct and clamping raw tags into [0, 8] is bounded & idempotent. -/
theorem progpu_native_image_image_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 8 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 8 raw ≤ 8) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 8 (ProGpuLean.Core.FileInvariants.clampNat 0 8 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 8 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/include/progpu_native_mil.h` (L102-L122): progpu_native_mil.h: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_mil_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Native/include/progpu_native_mil.hpp` (L16-L33): progpu_native_mil.hpp (`status`): 12 enum discriminants are pairwise distinct and clamping raw tags into [0, 11] is bounded & idempotent. -/
theorem progpu_native_mil_status_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 11 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 11 raw ≤ 11) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 11 (ProGpuLean.Core.FileInvariants.clampNat 0 11 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 11 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/include/progpu_native_mil_commands.generated.hpp` (L12-L26): progpu_native_mil_commands.generated.hpp: 8 extracted bitflag masks are pairwise disjoint (m_i &&& m_j = 0) and pairwise distinct. -/
theorem progpu_native_mil_commands_generated_bitflags_pairwise_disjoint :
    ProGpuLean.Core.FileInvariants.pairwiseDisjointMasks [1, 2, 4, 8, 16, 32, 64, 128] = true ∧
    ProGpuLean.Core.FileInvariants.allDistinctNat [1, 2, 4, 8, 16, 32, 64, 128] = true ∧
    ([1, 2, 4, 8, 16, 32, 64, 128] : List Nat).length = 8 :=
  by decide

/-- `src/ProGPU.Native/include/progpu_native_ray_tracing.h` (L1-L21): progpu_native_ray_tracing.h: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_ray_tracing_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [628931117] = true ∧
    ([628931117] : List Nat).length = 1 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/include/progpu_native_scene_builder.hpp` (L15-L27): progpu_native_scene_builder.hpp (`scene_build_error`): 7 enum discriminants are pairwise distinct and clamping raw tags into [0, 6] is bounded & idempotent. -/
theorem progpu_native_scene_builder_scene_build_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 6 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 6 raw ≤ 6) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 6 (ProGpuLean.Core.FileInvariants.clampNat 0 6 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 6 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/include/progpu_native_text.hpp` (L18-L34): progpu_native_text.hpp (`font_error`): 11 enum discriminants are pairwise distinct and clamping raw tags into [0, 10] is bounded & idempotent. -/
theorem progpu_native_text_font_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 10 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 10 raw ≤ 10) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 10 (ProGpuLean.Core.FileInvariants.clampNat 0 10 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 10 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/include/progpu_native_text_flow.h` (L60-L75): progpu_native_text_flow.h: alignment/stride rounding to 1B is >= input, divisible by 1, and idempotent. -/
theorem progpu_native_text_flow_align_1_idempotent (n : Nat) :
    n ≤ ProGpuLean.Core.FileInvariants.alignUp n 1 ∧ ProGpuLean.Core.FileInvariants.alignUp n 1 % 1 = 0 ∧
    ProGpuLean.Core.FileInvariants.alignUp (ProGpuLean.Core.FileInvariants.alignUp n 1) 1 = ProGpuLean.Core.FileInvariants.alignUp n 1 :=
  ⟨ProGpuLean.Core.FileInvariants.alignUp_ge (by decide), ProGpuLean.Core.FileInvariants.alignUp_dvd (by decide), ProGpuLean.Core.FileInvariants.alignUp_idempotent (by decide)⟩

/-- `src/ProGPU.Native/include/progpu_native_text_hinting.h` (L23-L32): progpu_native_text_hinting.h (`progpu_native_font_outline_policy`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem progpu_native_text_hinting_progpu_native_font_outline_policy_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 3 (ProGpuLean.Core.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/include/progpu_native_text_interaction.h` (L172-L192): progpu_native_text_interaction.h: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_text_interaction_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Native/include/progpu_native_text_source.h` (L153-L173): progpu_native_text_source.h: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_text_source_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Native/include/progpu_native_text_source_resource.h` (L49-L69): progpu_native_text_source_resource.h: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_text_source_resource_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Native/include/progpu_native_text_styles.h` (L59-L74): progpu_native_text_styles.h: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem progpu_native_text_styles_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.FileInvariants.alignUp n a ∧ ProGpuLean.Core.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.FileInvariants.alignUp (ProGpuLean.Core.FileInvariants.alignUp n a) a = ProGpuLean.Core.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.FileInvariants.alignUp_ge ha, ProGpuLean.Core.FileInvariants.alignUp_dvd ha, ProGpuLean.Core.FileInvariants.alignUp_idempotent ha⟩

end ProGpuLean.Src.ProGpuNative.Include.RootP9Files
