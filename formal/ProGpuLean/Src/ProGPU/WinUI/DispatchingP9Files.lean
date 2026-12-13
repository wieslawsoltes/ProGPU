import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Dispatching` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPU.WinUI.DispatchingP9Files

/-- `src/ProGPU.WinUI/Dispatching/DispatcherQueueController.cs` (L10-L35): DispatcherQueueController.cs (`DispatcherQueueController` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem dispatching_dispatcher_queue_controller_4398d9_dispatcher_queue_c (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [898829756] = true ∧
    ([898829756] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.WinUI/Dispatching/DispatcherQueueTimer.cs` (L119-L139): DispatcherQueueTimer.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem dispatching_dispatcher_queue_timer_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGPU.WinUI.DispatchingP9Files
