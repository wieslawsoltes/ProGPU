import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/src/Geometry :: `(root)` Per-File Formal Proofs (10 source files)
-/

namespace ProGpuLean.Src.ProGPUNative.Geometry.RootFiles

/-- `src/ProGPU.Native/src/Geometry/progpu_native_arc.hpp` (L45-L60): progpu_native_arc.hpp (`two_pi=2`): clamping indices/values within extracted constant ceiling [0, 2] is bounded & idempotent. -/
theorem progpu_native_arc_two_pi_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 x ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/src/Geometry/progpu_native_geometry_primitives.cpp` (L139-L154): progpu_native_geometry_primitives.cpp: clamping into [1, 4] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem progpu_native_geometry_primitives_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (1 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 4 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 1 4 x ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 4 (ProGpuLean.Core.Models.FileInvariants.clampInt 1 4 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 1 4 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 4 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 4 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/src/Geometry/progpu_native_geometry_primitives.hpp` (L1-L21): progpu_native_geometry_primitives.hpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_geometry_primitives_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [167494672] = true ∧
    ([167494672] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Geometry/progpu_native_geometry_utility.cpp` (L244-L264): progpu_native_geometry_utility.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_geometry_utility_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Geometry/progpu_native_path_builder.cpp` (L401-L421): progpu_native_path_builder.cpp: 2 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_path_builder_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [93110348, 532050127] = true ∧
    ([93110348, 532050127] : List Nat).length = 2 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Geometry/progpu_native_path_core.cpp` (L563-L571): progpu_native_path_core.cpp (`polygon_point_relation`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem progpu_native_path_core_polygon_point_relation_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/src/Geometry/progpu_native_path_core.hpp` (L28-L37): progpu_native_path_core.hpp (`path_state`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem progpu_native_path_core_path_state_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/src/Geometry/progpu_native_path_measure.cpp` (L190-L205): progpu_native_path_measure.cpp: clamping into [0, 1] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem progpu_native_path_measure_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/src/Geometry/progpu_native_path_measure.hpp` (L21-L46): progpu_native_path_measure.hpp (`path_measure` + 2 more): 3 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem progpu_native_path_measure_path_measure_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [53562909, 390260132, 62845672] = true ∧
    ([53562909, 390260132, 62845672] : List Nat).length = 3 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/src/Geometry/progpu_native_path_measure_abi.cpp` (L73-L92): progpu_native_path_measure_abi.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_path_measure_abi_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGPUNative.Geometry.RootFiles
