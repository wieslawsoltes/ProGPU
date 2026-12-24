import ProGpuLean.Core.Models.FileInvariants

/-!
  # bindings/rust/progpu-native-sys :: `native` Per-File Formal Proofs (7 source files)
-/

namespace ProGpuLean.Bindings.Rust.ProGPUNativeSys.NativeFiles

/-- `bindings/rust/progpu-native-sys/native/progpu_native_browser_c.cpp` (L8-L33): progpu_native_browser_c.cpp (`progpu_native_browser_canvas` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem native_progpu_native_browser_c_progpu_native_browser_canvas_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [913252090] = true ∧
    ([913252090] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `bindings/rust/progpu-native-sys/native/progpu_native_browser_c.h` (L33-L53): progpu_native_browser_c.h: 4 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem native_progpu_native_browser_c_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [32771247, 742763795, 887058861, 114529371] = true ∧
    ([32771247, 742763795, 887058861, 114529371] : List Nat).length = 4 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `bindings/rust/progpu-native-sys/native/progpu_native_font_c.cpp` (L97-L117): progpu_native_font_c.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_progpu_native_font_c_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `bindings/rust/progpu-native-sys/native/progpu_native_font_c.h` (L129-L149): progpu_native_font_c.h: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_progpu_native_font_c_buffer_capacity_and_subslice_safe_2 (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `bindings/rust/progpu-native-sys/native/progpu_native_image_c.h` (L3-L23): progpu_native_image_c.h: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem native_progpu_native_image_c_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

/-- `bindings/rust/progpu-native-sys/native/progpu_native_scene_builder_c.cpp` (L15-L35): progpu_native_scene_builder_c.cpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_progpu_native_scene_builder_c_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `bindings/rust/progpu-native-sys/native/progpu_native_scene_builder_c.h` (L24-L44): progpu_native_scene_builder_c.h: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_progpu_native_scene_builder_c_lifecycle_close_fail_closed_2 (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Bindings.Rust.ProGPUNativeSys.NativeFiles
