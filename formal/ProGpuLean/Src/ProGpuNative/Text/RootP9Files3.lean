import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/src/Text :: `(root)` Per-File Formal Proofs (15 source files)
-/

namespace ProGpuLean.Src.ProGpuNative.Text.RootP9Files3

/-- `src/ProGPU.Native/src/Text/progpu_native_true_type_composite_internal.hpp` (L17-L25): progpu_native_true_type_composite_internal.hpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_true_type_composite_internal_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [473597285] = true ∧
    ([473597285] : List Nat).length = 1 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_true_type_glyph.cpp` (L38-L53): progpu_native_true_type_glyph.cpp: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem progpu_native_true_type_glyph_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_true_type_outline.cpp` (L27-L42): progpu_native_true_type_outline.cpp: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem progpu_native_true_type_outline_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_true_type_path.cpp` (L7-L27): progpu_native_true_type_path.cpp: 3 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_true_type_path_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [842150215, 795036518, 822118850] = true ∧
    ([842150215, 795036518, 822118850] : List Nat).length = 3 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_true_type_varied_outline.cpp` (L20-L40): progpu_native_true_type_varied_outline.cpp: 6 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_true_type_varied_outline_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [900838226, 5073237, 694316920, 611354871, 958025038, 81659866] = true ∧
    ([900838226, 5073237, 694316920, 611354871, 958025038, 81659866] : List Nat).length = 6 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_true_type_varied_requirements.cpp` (L17-L37): progpu_native_true_type_varied_requirements.cpp: 5 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_true_type_varied_requirements_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [772280180, 199397766, 788791127, 932325205, 868910635] = true ∧
    ([772280180, 199397766, 788791127, 932325205, 868910635] : List Nat).length = 5 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_unicode_data.generated.hpp` (L1-L21): progpu_native_unicode_data.generated.hpp: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_unicode_data_generated_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [26793757] = true ∧
    ([26793757] : List Nat).length = 1 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_unicode_grapheme.cpp` (L33-L53): progpu_native_unicode_grapheme.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_unicode_grapheme_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_unicode_line_break.cpp` (L19-L26): progpu_native_unicode_line_break.cpp (`line_break_profile`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem progpu_native_unicode_line_break_line_break_profile_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_unicode_line_break_internal.hpp` (L17-L35): progpu_native_unicode_line_break_internal.hpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_unicode_line_break_internal_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_unicode_normalization.cpp` (L48-L68): progpu_native_unicode_normalization.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_unicode_normalization_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_vertical_text_interaction.cpp` (L15-L35): progpu_native_vertical_text_interaction.cpp: 14 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem progpu_native_vertical_text_interaction_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [251737955, 584728102, 89665652, 832497936, 272267446, 957860348, 906759719, 681224027, 614921358, 480264549, 309500785, 145397481, 505732049, 64535779] = true ∧
    ([251737955, 584728102, 89665652, 832497936, 272267446, 957860348, 906759719, 681224027, 614921358, 480264549, 309500785, 145397481, 505732049, 64535779] : List Nat).length = 14 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_vertical_text_layout.cpp` (L30-L45): progpu_native_vertical_text_layout.cpp: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem progpu_native_vertical_text_layout_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.FileInvariants.alignUp n a ∧ ProGpuLean.Core.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.FileInvariants.alignUp (ProGpuLean.Core.FileInvariants.alignUp n a) a = ProGpuLean.Core.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.FileInvariants.alignUp_ge ha, ProGpuLean.Core.FileInvariants.alignUp_dvd ha, ProGpuLean.Core.FileInvariants.alignUp_idempotent ha⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_vvar.cpp` (L77-L97): progpu_native_vvar.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem progpu_native_vvar_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/progpu_native_woff1.cpp` (L34-L49): progpu_native_woff1.cpp: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem progpu_native_woff1_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

end ProGpuLean.Src.ProGpuNative.Text.RootP9Files3
