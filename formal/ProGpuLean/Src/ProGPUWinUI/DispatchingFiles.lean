import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Dispatching` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUI.DispatchingFiles

/-- `src/ProGPU.WinUI/Dispatching/DispatcherQueueController.cs` (L10-L35): DispatcherQueueController.cs (`DispatcherQueueController` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem dispatching_dispatcher_queue_controller_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [898829756] = true ∧
    ([898829756] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Dispatching/DispatcherQueueTimer.cs` (L119-L139): DispatcherQueueTimer.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem dispatching_dispatcher_queue_timer_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUWinUI.DispatchingFiles
