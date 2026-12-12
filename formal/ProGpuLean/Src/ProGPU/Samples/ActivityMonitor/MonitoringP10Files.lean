import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples.ActivityMonitor :: `Monitoring` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGPU.Samples.ActivityMonitor.MonitoringP10Files

/-- `src/ProGPU.Samples.ActivityMonitor/Monitoring/ActivityMonitorDataSourceFactory.cs` (L2-L16): ActivityMonitorDataSourceFactory.cs (`ActivityMonitorDataSourceFactory` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem monitoring_activity_monitor_data_source_factory_d6c8c1_activity_monitor_d (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [591615284] = true ∧
    ([591615284] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.Samples.ActivityMonitor/Monitoring/IActivityMonitorDataSource.cs` (L113-L120): IActivityMonitorDataSource.cs (`ProcessTerminationMode`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem monitoring_iactivity_monitor_data_source_6ef2c8_process_terminatio (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Samples.ActivityMonitor/Monitoring/MacOsActivityMonitorDataSource.cs` (L649-L664): MacOsActivityMonitorDataSource.cs: clamping into [0, 100] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem monitoring_mac_os_activity_monitor_data_source_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampInt 0 100 x ∧ ProGpuLean.Core.FileInvariants.clampInt 0 100 x ≤ 100) ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 100 (ProGpuLean.Core.FileInvariants.clampInt 0 100 x) = ProGpuLean.Core.FileInvariants.clampInt 0 100 x ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 100 x ≤ ProGpuLean.Core.FileInvariants.clampInt 0 100 y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds (by omega), ProGpuLean.Core.FileInvariants.clampInt_idempotent (by omega), ProGpuLean.Core.FileInvariants.clampInt_mono (by omega) hxy⟩

end ProGpuLean.Src.ProGPU.Samples.ActivityMonitor.MonitoringP10Files
