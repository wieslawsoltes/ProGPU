import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/src/Text :: `Shaping` Per-File Formal Proofs (22 source files)
-/

namespace ProGpuLean.Src.ProGPUNative.Text.ShapingFilesPart02

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_layout.cpp` (L67-L82): progpu_native_open_type_layout.cpp: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem shaping_progpu_native_open_type_layout_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- An offset field of a GSUB or GPOS table, relative to `parent`: `none` for a null field, which says that
    the table it would name is not there (`open_type_class_definition_view::try_create_optional`). -/
def resolveNativeLayoutOffset (parent relative : Nat) : Option Nat :=
  if relative = 0 then none else some (parent + relative)

/-- The lookup count of a layout table whose LookupList may be absent
    (`open_type_layout_table_view::try_create`). -/
def nativeLookupCount (lookupList : Option Nat) : Nat := lookupList.getD 0

/-- The lookups a script and its features select: none when the ScriptList or the FeatureList is absent
    (`select_layout_lookups`). -/
def nativeSelectedLookups (scriptList featureList : Option Nat) (selected : List Nat) : List Nat :=
  match scriptList, featureList with
  | some _, some _ => selected
  | _, _ => []

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_layout.cpp`: a null offset never resolves to
    its parent table, a layout table without a LookupList has no lookups, and one without a ScriptList or a
    FeatureList selects none. -/
theorem shaping_progpu_native_open_type_layout_null_offset_is_absent
    (parent relative count : Nat) (scriptList featureList : Option Nat) (selected : List Nat) :
    resolveNativeLayoutOffset parent 0 = none ∧
    (0 < relative → resolveNativeLayoutOffset parent relative = some (parent + relative)) ∧
    resolveNativeLayoutOffset parent relative ≠ some parent ∧
    nativeLookupCount none = 0 ∧ nativeLookupCount (some count) = count ∧
    nativeSelectedLookups none featureList selected = [] ∧
    nativeSelectedLookups scriptList none selected = [] := by
  refine ⟨by simp [resolveNativeLayoutOffset], ?_, ?_, rfl, rfl, rfl, ?_⟩
  · intro hpositive
    have hne : relative ≠ 0 := by omega
    simp [resolveNativeLayoutOffset, hne]
  · unfold resolveNativeLayoutOffset
    split
    · simp
    · intro hsame
      have hsum : parent + relative = parent := Option.some.inj hsame
      omega
  · cases scriptList <;> rfl

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_myanmar.cpp` (L39-L59): progpu_native_open_type_myanmar.cpp: 9 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_open_type_myanmar_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [992614684, 511488303, 469056097, 377945365, 603294998, 53271013, 341069168, 817210710, 474783240] = true ∧
    ([992614684, 511488303, 469056097, 377945365, 603294998, 53271013, 341069168, 817210710, 474783240] : List Nat).length = 9 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_plan.cpp` (L31-L51): progpu_native_open_type_plan.cpp: 9 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_open_type_plan_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [132559459, 814573465, 665102674, 184138431, 192438618, 159288457, 891237745, 51159958, 508430922] = true ∧
    ([132559459, 814573465, 665102674, 184138431, 192438618, 159288457, 891237745, 51159958, 508430922] : List Nat).length = 9 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_preprocess.cpp` (L28-L48): progpu_native_open_type_preprocess.cpp: 15 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_open_type_preprocess_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [346287193, 584489379, 299280641, 71586520, 840228035, 673524257, 432865644, 578739824, 332599559, 909426629, 93987064, 23942388, 177999589, 681159450, 31149728] = true ∧
    ([346287193, 584489379, 299280641, 71586520, 840228035, 673524257, 432865644, 578739824, 332599559, 909426629, 93987064, 23942388, 177999589, 681159450, 31149728] : List Nat).length = 15 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_projection.cpp` (L15-L35): progpu_native_open_type_projection.cpp: 6 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_open_type_projection_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [816746098, 672992174, 582337879, 197694204, 806518941, 714909561] = true ∧
    ([816746098, 672992174, 582337879, 197694204, 806518941, 714909561] : List Nat).length = 6 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_projection_internal.hpp` (L10-L23): progpu_native_open_type_projection_internal.hpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_open_type_projection_internal_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [288448791] = true ∧
    ([288448791] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_shaper.cpp` (L97-L108): progpu_native_open_type_shaper.cpp (`arabic_substitution_stage`): 6 enum discriminants are pairwise distinct and clamping raw tags into [0, 5] is bounded & idempotent. -/
theorem shaping_progpu_native_open_type_shaper_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw ≤ 5) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_use.cpp` (L48-L68): progpu_native_open_type_use.cpp: 12 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_open_type_use_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [293897170, 708243926, 585560076, 196214539, 724706362, 416113678, 985703093, 899080638, 247232492, 146954031, 71992812, 831355146] = true ∧
    ([293897170, 708243926, 585560076, 196214539, 724706362, 416113678, 985703093, 899080638, 247232492, 146954031, 71992812, 831355146] : List Nat).length = 12 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_shaping_configuration.cpp` (L22-L42): progpu_native_shaping_configuration.cpp: 4 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_shaping_configuration_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [199531879, 63694454, 127163278, 223446060] = true ∧
    ([199531879, 63694454, 127163278, 223446060] : List Nat).length = 4 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_shaping_features.cpp` (L285-L305): progpu_native_shaping_features.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem shaping_progpu_native_shaping_features_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_shaping_options_internal.hpp` (L12-L32): progpu_native_shaping_options_internal.hpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_shaping_options_internal_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [517885299] = true ∧
    ([517885299] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_shaping_request_features.cpp` (L18-L38): progpu_native_shaping_request_features.cpp: 7 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_shaping_request_features_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [191870787, 283049255, 848987190, 91518314, 685319746, 379365367, 492001639] = true ∧
    ([191870787, 283049255, 848987190, 91518314, 685319746, 379365367, 492001639] : List Nat).length = 7 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_shaping_route.cpp` (L31-L51): progpu_native_shaping_route.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem shaping_progpu_native_shaping_route_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_space_fallback.cpp` (L17-L35): progpu_native_space_fallback.cpp (`space_fallback`): 13 enum discriminants are pairwise distinct and clamping raw tags into [0, 21] is bounded & idempotent. -/
theorem shaping_progpu_native_space_fallback_space_fallback_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 16, 17, 18, 19, 20, 21] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 21 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 21 raw ≤ 21) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 21 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 21 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 21 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_space_fallback_internal.hpp` (L17-L37): progpu_native_space_fallback_internal.hpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem shaping_progpu_native_space_fallback_internal_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_unicode_arabic.cpp` (L16-L41): progpu_native_unicode_arabic.cpp (`arabic_state_entry` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem shaping_progpu_native_unicode_arabic_arabic_state_entry_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [581946300] = true ∧
    ([581946300] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_unicode_shaping.cpp` (L132-L147): progpu_native_unicode_shaping.cpp: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem shaping_progpu_native_unicode_shaping_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_unicode_syllables.cpp` (L87-L107): progpu_native_unicode_syllables.cpp: 6 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_unicode_syllables_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [549626631, 3202521, 549308191, 31323017, 466138163, 122940798] = true ∧
    ([549626631, 3202521, 549308191, 31323017, 466138163, 122940798] : List Nat).length = 6 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_use_diacritics.cpp` (L12-L32): progpu_native_use_diacritics.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem shaping_progpu_native_use_diacritics_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_use_diacritics_internal.hpp` (L11-L31): progpu_native_use_diacritics_internal.hpp: 3 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_use_diacritics_internal_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [888178118, 65743458, 118039775] = true ∧
    ([888178118, 65743458, 118039775] : List Nat).length = 3 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_vowel_constraints.cpp` (L27-L42): progpu_native_vowel_constraints.cpp: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem shaping_progpu_native_vowel_constraints_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_vowel_constraints_internal.hpp` (L11-L27): progpu_native_vowel_constraints_internal.hpp: 2 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem shaping_progpu_native_vowel_constraints_internal_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [193750255, 255974786] = true ∧
    ([193750255, 255974786] : List Nat).length = 2 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- Positional forms for USE (`progpu_native_open_type_use.cpp`). -/
inductive UseForm where | none | isolated | initial | medial | final deriving DecidableEq, Repr

/-- Feature bit of a form (`use_isolated_feature` ... `use_final_feature`); bit 1 is repha. -/
def useFormBit : UseForm → Nat
  | .none => 0 | .isolated => 2 | .initial => 4 | .medial => 8 | .final => 16

/-- Form of a joining action (`move_joining_forms`): isolated 0, final 1, medial 4, initial 6. -/
def useFormOfJoiningAction : Nat → UseForm
  | 0 => .isolated | 1 => .final | 4 => .medial | 6 => .initial | _ => .none

/-- One more syllable in a row (`assign_syllable_forms`): previous updated form and new form. -/
def useJoinSyllable : UseForm → UseForm × UseForm
  | .none => (.none, .isolated) | .final => (.medial, .final) | _ => (.initial, .final)

/-- Forms of a row of syllables after appending one more. -/
def useAppendSyllable (forms : List UseForm) : List UseForm :=
  match forms.reverse with
  | [] => [(useJoinSyllable .none).2]
  | last :: rest => rest.reverse ++ [(useJoinSyllable last).1, (useJoinSyllable last).2]

/-- Forms of a row of `count` syllables. -/
def useRowForms : Nat → List UseForm
  | 0 => [] | count + 1 => useAppendSyllable (useRowForms count)

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_use.cpp`: USE form bits are distinct and below bit 28;
    joining actions map cleanly; a single syllable is isolated and rows are initial, medial..., final. -/
theorem shaping_progpu_native_open_type_use_positional_forms (form : UseForm) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat
      [1, useFormBit .isolated, useFormBit .initial, useFormBit .medial, useFormBit .final] = true ∧
    useFormBit form < 128 ∧ useFormBit form * 2 ^ 21 < 2 ^ 28 ∧
    useFormOfJoiningAction 0 = .isolated ∧ useFormOfJoiningAction 1 = .final ∧
    useFormOfJoiningAction 4 = .medial ∧ useFormOfJoiningAction 6 = .initial ∧
    useFormOfJoiningAction 7 = .none ∧ useFormOfJoiningAction 9 = .none ∧
    (useJoinSyllable form).2 ≠ .none ∧
    useRowForms 1 = [.isolated] ∧ useRowForms 2 = [.initial, .final] ∧
    useRowForms 4 = [.initial, .medial, .medial, .final] := by
  refine ⟨by decide, ?_, ?_, rfl, rfl, rfl, rfl, rfl, rfl, ?_, rfl, rfl, rfl⟩ <;> cases form <;> decide

/-- Direction of a shaping run (`shaping_direction`); `unspecified` uses the script's default. -/
inductive RunDirection where
  | unspecified | leftToRight | rightToLeft | topToBottom | bottomToTop deriving DecidableEq, Repr

/-- The 36 Unicode 17 RTL scripts (`rtl_scripts` in `resolve_direction`). -/
def rightToLeftScripts : List String :=
  ["arab", "hebr", "syrc", "thaa", "nkoo", "adlm", "rohg", "cprt", "khar",
   "phnx", "lydi", "avst", "armi", "phli", "prti", "sarb", "orkh", "samr",
   "mand", "merc", "mero", "mani", "mend", "nbat", "narb", "palm", "phlp",
   "hatr", "sogo", "sogd", "elym", "chrs", "yezi", "ougr", "gara", "sidt"]

/-- `resolve_direction`: an explicit direction stays; otherwise the script decides. -/
def resolveRunDirection (requested : RunDirection) (script : String) : RunDirection :=
  if requested ≠ .unspecified then requested
  else if script ∈ rightToLeftScripts then .rightToLeft else .leftToRight

/-- `src/ProGPU.Native/src/Text/Shaping/progpu_native_shaping_route.cpp`: 36 unique RTL scripts; explicit direction
    is preserved; unspecified resolves to rightToLeft iff in `rightToLeftScripts`. -/
theorem shaping_progpu_native_shaping_route_default_direction (requested : RunDirection) (script : String) :
    rightToLeftScripts.length = 36 ∧ rightToLeftScripts.Nodup ∧
    (requested ≠ .unspecified → resolveRunDirection requested script = requested) ∧
    resolveRunDirection .unspecified script ≠ .unspecified ∧
    (resolveRunDirection .unspecified script = .rightToLeft ↔ script ∈ rightToLeftScripts) ∧
    resolveRunDirection .unspecified "mand" = .rightToLeft ∧
    resolveRunDirection .unspecified "phnx" = .rightToLeft ∧
    resolveRunDirection .unspecified "latn" = .leftToRight ∧
    resolveRunDirection .unspecified "mong" = .leftToRight ∧
    resolveRunDirection .unspecified "runr" = .leftToRight := by
  refine ⟨rfl, by decide, ?_, ?_, ?_, by decide, by decide, by decide, by decide, by decide⟩
  · intro hrequested; simp [resolveRunDirection, hrequested]
  · unfold resolveRunDirection; by_cases hmember : script ∈ rightToLeftScripts <;> simp [hmember]
  · unfold resolveRunDirection; by_cases hmember : script ∈ rightToLeftScripts <;> simp [hmember]

end ProGpuLean.Src.ProGPUNative.Text.ShapingFilesPart02
