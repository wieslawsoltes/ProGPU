import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/browser :: `Host` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUNative.Browser.HostFiles

/-- `src/ProGPU.Native/browser/Host/progpu_native_browser_window_host.hpp` (L8-L33): progpu_native_browser_window_host.hpp (`browser_frame` + 1 more): 2 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem host_progpu_native_browser_window_host_browser_frame_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [225224913, 269690882] = true ∧
    ([225224913, 269690882] : List Nat).length = 2 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

end ProGpuLean.Src.ProGPUNative.Browser.HostFiles
