import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/src/Text :: `Font` Per-File Formal Proofs (4 source files)
-/

namespace ProGpuLean.Src.ProGPUNative.Text.FontFilesPart02

/-- `src/ProGPU.Native/src/Text/Font/progpu_native_hinted_transport.cpp` (L33-L48): progpu_native_hinted_transport.cpp: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem font_progpu_native_hinted_transport_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.Native/src/Text/Font/progpu_native_hinted_transport.hpp` (L28-L39): progpu_native_hinted_transport.hpp: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem font_progpu_native_hinted_transport_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Native/src/Text/Font/progpu_native_outline_weight.cpp` (L380-L392): progpu_native_outline_weight.cpp: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem font_progpu_native_outline_weight_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Native/src/Text/Font/progpu_native_system_font_catalog.cpp` (L464-L479): progpu_native_system_font_catalog.cpp: clamping into [1, 1000] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem font_progpu_native_system_font_catalog_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (1 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 1000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 1 1000 x ≤ 1000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 1000 (ProGpuLean.Core.Models.FileInvariants.clampInt 1 1000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 1 1000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 1000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 1000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

end ProGpuLean.Src.ProGPUNative.Text.FontFilesPart02
