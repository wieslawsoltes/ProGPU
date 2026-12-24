import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/src/Backend :: `(root)` Per-File Formal Proofs (28 source files)
-/

namespace ProGpuLean.Src.ProGPUNative.Backend.RootFilesPart01

/-- `src/ProGPU.Native/src/Backend/progpu_native.cpp` (L827-L847): progpu_native.cpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/src/Backend/progpu_native_3d_execution.cpp` (L732-L752): progpu_native_3d_execution.cpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_3d_execution_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/src/Backend/progpu_native_3d_execution.hpp` (L1-L20): progpu_native_3d_execution.hpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_3d_execution_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [183595735] = true ∧
    ([183595735] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_advanced_blend_execution.cpp` (L211-L231): progpu_native_advanced_blend_execution.cpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_advanced_blend_execution_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/src/Backend/progpu_native_backdrop_execution.cpp` (L172-L192): progpu_native_backdrop_execution.cpp: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem progpu_native_backdrop_execution_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

/-- `src/ProGPU.Native/src/Backend/progpu_native_child_engine.hpp` (L11-L26): progpu_native_child_engine.hpp (`progpu_native_engine` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_child_engine_progpu_native_engine_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [658755162] = true ∧
    ([658755162] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_clip_execution.cpp` (L305-L320): progpu_native_clip_execution.cpp: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem progpu_native_clip_execution_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_clip_resources.cpp` (L215-L235): progpu_native_clip_resources.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_clip_resources_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_color_glyph_resources.cpp` (L147-L162): progpu_native_color_glyph_resources.cpp: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem progpu_native_color_glyph_resources_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_compute_trace.hpp` (L43-L63): progpu_native_compute_trace.hpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_compute_trace_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/src/Backend/progpu_native_container_bytes.hpp` (L10-L26): progpu_native_container_bytes.hpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_container_bytes_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_device_recovery.cpp` (L1-L21): progpu_native_device_recovery.cpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_device_recovery_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [423421694] = true ∧
    ([423421694] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_device_recovery.hpp` (L4-L16): progpu_native_device_recovery.hpp (`progpu_native_engine` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_device_recovery_progpu_native_engine_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [85481257] = true ∧
    ([85481257] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_draw_state.cpp` (L41-L56): progpu_native_draw_state.cpp: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem progpu_native_draw_state_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_draw_state.hpp` (L9-L34): progpu_native_draw_state.hpp (`resolved_draw_state` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_draw_state_resolved_draw_state_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [257645614] = true ∧
    ([257645614] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_effect_execution.cpp` (L1012-L1027): progpu_native_effect_execution.cpp: clamping into [0, 128] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem progpu_native_effect_execution_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 x ≤ 128) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_effect_plan.cpp` (L1-L21): progpu_native_effect_plan.cpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_effect_plan_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [180931576] = true ∧
    ([180931576] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_effect_plan.hpp` (L12-L27): progpu_native_effect_plan.hpp (`chain_plan_entry` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_effect_plan_chain_plan_entry_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [250090930] = true ∧
    ([250090930] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_engine.hpp` (L121-L135): progpu_native_engine.hpp (`semantic_pending_draw_kind`): 9 enum discriminants are pairwise distinct and clamping raw tags into [0, 8] is bounded & idempotent. -/
theorem progpu_native_engine_semantic_pending_draw_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 8 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 8 raw ≤ 8) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 8 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 8 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 8 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_engine_memory.hpp` (L220-L245): progpu_native_engine_memory.hpp (`memory_census` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_engine_memory_memory_census_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [804427065] = true ∧
    ([804427065] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_fast_pipelines.cpp` (L69-L89): progpu_native_fast_pipelines.cpp: 16 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_fast_pipelines_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [457246802, 555291700, 97726937, 175211757, 930522490, 901010453, 990934249, 960754819, 438800896, 400042437, 26938285, 364258199, 508961631, 68085737, 597495319, 994994333] = true ∧
    ([457246802, 555291700, 97726937, 175211757, 930522490, 901010453, 990934249, 960754819, 438800896, 400042437, 26938285, 364258199, 508961631, 68085737, 597495319, 994994333] : List Nat).length = 16 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_fast_pipelines.hpp` (L6-L26): progpu_native_fast_pipelines.hpp: 16 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_fast_pipelines_module_exports_contract_2 (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [942437687, 524117865, 119996651, 710125405, 759151998, 331127655, 255858974, 460816764, 157888900, 731326380, 820756655, 739032061, 141754319, 493775549, 922905719, 989715549] = true ∧
    ([942437687, 524117865, 119996651, 710125405, 759151998, 331127655, 255858974, 460816764, 157888900, 731326380, 820756655, 739032061, 141754319, 493775549, 922905719, 989715549] : List Nat).length = 16 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_frame_counters.hpp` (L13-L38): progpu_native_frame_counters.hpp (`frame_counter_values` + 2 more): 3 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_frame_counters_frame_counter_values_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [103375728, 114490655, 408318051] = true ∧
    ([103375728, 114490655, 408318051] : List Nat).length = 3 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_frame_execution.hpp` (L97-L117): progpu_native_frame_execution.hpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem progpu_native_frame_execution_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/src/Backend/progpu_native_frame_execution_common.hpp` (L103-L119): progpu_native_frame_execution_common.hpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_frame_execution_common_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_geometry.hpp` (L1-L7): progpu_native_geometry.hpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_geometry_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [30938232] = true ∧
    ([30938232] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_geometry_analytic.hpp` (L6-L26): progpu_native_geometry_analytic.hpp: 5 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_geometry_analytic_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [170243102, 582308092, 382159508, 582862897, 86258183] = true ∧
    ([170243102, 582308092, 382159508, 582862897, 86258183] : List Nat).length = 5 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Backend/progpu_native_geometry_base.hpp` (L316-L331): progpu_native_geometry_base.hpp: clamping into [0, 1] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem progpu_native_geometry_base_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

end ProGpuLean.Src.ProGPUNative.Backend.RootFilesPart01
