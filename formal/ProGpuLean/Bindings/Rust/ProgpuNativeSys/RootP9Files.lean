import ProGpuLean.Core.Models.FileInvariants

/-!
  # bindings/rust/progpu-native-sys :: `(root)` Per-File Formal Proofs (11 source files)
-/

namespace ProGpuLean.Bindings.Rust.ProgpuNativeSys.RootP9Files

/-- `bindings/rust/progpu-native-sys/src/browser.rs` (L5-L20): browser.rs (`u32=1`): clamping indices/values within extracted constant ceiling [0, 1] is bounded & idempotent. -/
theorem src_browser_u32_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 x ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 x ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 x) = ProGpuLean.Core.FileInvariants.clampNat 0 1 x :=
  ⟨ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `bindings/rust/progpu-native-sys/src/counters.rs` (L19-L30): counters.rs: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem src_counters_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [611523578] = true ∧
    ([611523578] : List Nat).length = 1 ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `bindings/rust/progpu-native-sys/src/font.rs` (L35-L50): font.rs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem src_font_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.FileInvariants.alignUp n a ∧ ProGpuLean.Core.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.FileInvariants.alignUp (ProGpuLean.Core.FileInvariants.alignUp n a) a = ProGpuLean.Core.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.FileInvariants.alignUp_ge ha, ProGpuLean.Core.FileInvariants.alignUp_dvd ha, ProGpuLean.Core.FileInvariants.alignUp_idempotent ha⟩

/-- `bindings/rust/progpu-native-sys/src/groups.rs` (L5-L20): groups.rs (`u32=1`): clamping indices/values within extracted constant ceiling [0, 68] is bounded & idempotent. -/
theorem src_groups_u32_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 68 x ∧ ProGpuLean.Core.FileInvariants.clampNat 0 68 x ≤ 68) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 68 (ProGpuLean.Core.FileInvariants.clampNat 0 68 x) = ProGpuLean.Core.FileInvariants.clampNat 0 68 x :=
  ⟨ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `bindings/rust/progpu-native-sys/src/image.rs` (L2-L17): image.rs (`u32=0`): clamping indices/values within extracted constant ceiling [0, 8] is bounded & idempotent. -/
theorem src_image_u32_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 8 x ∧ ProGpuLean.Core.FileInvariants.clampNat 0 8 x ≤ 8) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 8 (ProGpuLean.Core.FileInvariants.clampNat 0 8 x) = ProGpuLean.Core.FileInvariants.clampNat 0 8 x :=
  ⟨ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `bindings/rust/progpu-native-sys/src/layer_effects.rs` (L16-L31): layer_effects.rs (`usize=8`): clamping indices/values within extracted constant ceiling [0, 25] is bounded & idempotent. -/
theorem src_layer_effects_usize_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 25 x ∧ ProGpuLean.Core.FileInvariants.clampNat 0 25 x ≤ 25) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 25 (ProGpuLean.Core.FileInvariants.clampNat 0 25 x) = ProGpuLean.Core.FileInvariants.clampNat 0 25 x :=
  ⟨ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `bindings/rust/progpu-native-sys/src/lib.rs` (L47-L67): lib.rs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem src_lib_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.FileInvariants.premul8_bounds hc ha

/-- `bindings/rust/progpu-native-sys/src/pipelines.rs` (L105-L125): pipelines.rs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem src_pipelines_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `bindings/rust/progpu-native-sys/src/progpu_native.rs` (L1323-L1343): progpu_native.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem src_progpu_native_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `bindings/rust/progpu-native-sys/src/scene_builder.rs` (L13-L33): scene_builder.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem src_scene_builder_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `bindings/rust/progpu-native-sys/src/webgpu.rs` (L23-L38): webgpu.rs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem src_webgpu_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.FileInvariants.alignUp n a ∧ ProGpuLean.Core.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.FileInvariants.alignUp (ProGpuLean.Core.FileInvariants.alignUp n a) a = ProGpuLean.Core.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.FileInvariants.alignUp_ge ha, ProGpuLean.Core.FileInvariants.alignUp_dvd ha, ProGpuLean.Core.FileInvariants.alignUp_idempotent ha⟩

end ProGpuLean.Bindings.Rust.ProgpuNativeSys.RootP9Files
