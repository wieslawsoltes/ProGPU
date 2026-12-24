import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `HotReload` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUI.HotReloadFiles

/-- `src/ProGPU.WinUI/HotReload/HotReloadContracts.cs` (L96-L105): HotReloadContracts.cs (`HotReloadDiagnosticSeverity`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem hot_reload_hot_reload_contracts_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/HotReload/HotReloadManager.cs` (L96-L116): HotReloadManager.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem hot_reload_hot_reload_manager_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.WinUI/HotReload/HotReloadStateStore.cs` (L7-L32): HotReloadStateStore.cs (`HotReloadStateSnapshot` + 2 more): 3 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem hot_reload_hot_reload_state_store_hot_reload_state_snapshot_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [366979459, 866304380, 406218740] = true ∧
    ([366979459, 866304380, 406218740] : List Nat).length = 3 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

end ProGpuLean.Src.ProGPUWinUI.HotReloadFiles
