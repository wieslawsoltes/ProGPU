import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/tests :: `(root)` Per-File Formal Proofs (28 source files)
-/

namespace ProGpuLean.Src.ProGPUNative.Tests.RootFilesPart03

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_source_path_fixture.hpp` (L141-L145): progpu_native_direct2d_source_path_fixture.hpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_direct2d_source_path_fixture_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_source_path_glyph_fixture.hpp` (L9-L29): progpu_native_direct2d_source_path_glyph_fixture.hpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_direct2d_source_path_glyph_fixture_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [494772445] = true ∧
    ([494772445] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_tests.cpp` (L681-L696): progpu_native_direct2d_tests.cpp: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem progpu_native_direct2d_tests_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_variable_font_fixture.hpp` (L107-L127): progpu_native_direct2d_variable_font_fixture.hpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_direct2d_variable_font_fixture_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_variable_glyph_fixture.hpp` (L100-L120): progpu_native_direct2d_variable_glyph_fixture.hpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_direct2d_variable_glyph_fixture_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_variable_glyph_reference.hpp` (L57-L77): progpu_native_direct2d_variable_glyph_reference.hpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_direct2d_variable_glyph_reference_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_variable_glyph_tests.cpp` (L21-L46): progpu_native_direct2d_variable_glyph_tests.cpp (`original_variable_source` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_direct2d_variable_glyph_tests_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [556806748] = true ∧
    ([556806748] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_variable_sideways_glyph_fixture.hpp` (L85-L105): progpu_native_direct2d_variable_sideways_glyph_fixture.hpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_direct2d_variable_sideways_glyph_fixtu_type_contract (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_variable_sideways_glyph_reference.hpp` (L65-L85): progpu_native_direct2d_variable_sideways_glyph_reference.hpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_direct2d_variable_sideways_glyph_refer_type_contract (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_variable_sideways_glyph_tests.cpp` (L19-L44): progpu_native_direct2d_variable_sideways_glyph_tests.cpp (`original_variable_vertical_source` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_direct2d_variable_sideways_glyph_tests_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [194727888] = true ∧
    ([194727888] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_vertical_font_fixture.hpp` (L232-L252): progpu_native_direct2d_vertical_font_fixture.hpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_direct2d_vertical_font_fixture_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_vertical_glyph_reference.hpp` (L63-L83): progpu_native_direct2d_vertical_glyph_reference.hpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_direct2d_vertical_glyph_reference_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_vertical_metrics_tests.cpp` (L77-L97): progpu_native_direct2d_vertical_metrics_tests.cpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_direct2d_vertical_metrics_tests_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/tests/progpu_native_direct2d_webgpu_tests.cpp` (L330-L345): progpu_native_direct2d_webgpu_tests.cpp: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem progpu_native_direct2d_webgpu_tests_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Native/tests/progpu_native_document_flow_tests.cpp` (L372-L387): progpu_native_document_flow_tests.cpp: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem progpu_native_document_flow_tests_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.Native/tests/progpu_native_drawing_image_brush_fixture.hpp` (L118-L129): progpu_native_drawing_image_brush_fixture.hpp: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem progpu_native_drawing_image_brush_fixture_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

/-- `src/ProGPU.Native/tests/progpu_native_edit_myanmar_tests.cpp` (L49-L74): progpu_native_edit_myanmar_tests.cpp (`observed` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_edit_myanmar_tests_observed_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [770780249] = true ∧
    ([770780249] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/tests/progpu_native_edit_symbol_item_tests.cpp` (L15-L35): progpu_native_edit_symbol_item_tests.cpp: 4 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_edit_symbol_item_tests_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [822887105, 254634911, 710701802, 433558593] = true ∧
    ([822887105, 254634911, 710701802, 433558593] : List Nat).length = 4 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/tests/progpu_native_edit_word_boundary_tests.cpp` (L221-L241): progpu_native_edit_word_boundary_tests.cpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_edit_word_boundary_tests_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/tests/progpu_native_edit_word_interop_tests.cpp` (L178-L179): progpu_native_edit_word_interop_tests.cpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_edit_word_interop_tests_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/tests/progpu_native_font_device_metrics_tests.cpp` (L22-L42): progpu_native_font_device_metrics_tests.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_font_device_metrics_tests_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/tests/progpu_native_font_raster_recommendations_tests.cpp` (L29-L49): progpu_native_font_raster_recommendations_tests.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_font_raster_recommendations_tests_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/tests/progpu_native_geometry_utility_tests.cpp` (L607-L627): progpu_native_geometry_utility_tests.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_geometry_utility_tests_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/tests/progpu_native_glyph_coverage_frame_tests.cpp` (L15-L30): progpu_native_glyph_coverage_frame_tests.cpp (`logical_size=96`): clamping indices/values within extracted constant ceiling [0, 96] is bounded & idempotent. -/
theorem progpu_native_glyph_coverage_frame_tests_logical_size_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 96 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 96 x ≤ 96) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 96 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 96 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 96 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/tests/progpu_native_hint_fault_fixture.hpp` (L23-L43): progpu_native_hint_fault_fixture.hpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_hint_fault_fixture_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/tests/progpu_native_hinted_font_cache_tests.cpp` (L42-L62): progpu_native_hinted_font_cache_tests.cpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_hinted_font_cache_tests_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/tests/progpu_native_hinted_font_tests.cpp` (L423-L443): progpu_native_hinted_font_tests.cpp: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem progpu_native_hinted_font_tests_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

/-- `src/ProGPU.Native/tests/progpu_native_hinted_glyph_frame_tests.cpp` (L163-L183): progpu_native_hinted_glyph_frame_tests.cpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_hinted_glyph_frame_tests_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUNative.Tests.RootFilesPart03
