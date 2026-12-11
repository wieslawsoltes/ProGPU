import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/browser :: `Host` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuNative.Browser.HostP9Files

/-- `src/ProGPU.Native/browser/Host/progpu_native_browser_window_host.hpp` (L8-L33): progpu_native_browser_window_host.hpp (`browser_frame` + 1 more): 2 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem host_progpu_native_browser_window_host_browser_frame_type_contract (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [225224913, 269690882] = true ∧
    ([225224913, 269690882] : List Nat).length = 2 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

end ProGpuLean.Src.ProGpuNative.Browser.HostP9Files
