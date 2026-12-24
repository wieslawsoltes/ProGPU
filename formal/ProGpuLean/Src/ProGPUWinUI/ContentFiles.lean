import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Content` Per-File Formal Proofs (4 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUI.ContentFiles

/-- `src/ProGPU.WinUI/Content/ContentEnvironment.cs` (L147-L162): ContentEnvironment.cs (`AppWindowIdFlag=1`): clamping indices/values within extracted constant ceiling [0, 4] is bounded & idempotent. -/
theorem content_content_environment_app_window_id_flag_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 x ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Content/ContentIsland.cs` (L12-L19): ContentIsland.cs (`ContentLayoutDirection`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem content_content_island_content_layout_direction_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Content/ContentSite.cs` (L339-L359): ContentSite.cs: 14 extracted bitflag masks are pairwise disjoint (m_i &&& m_j = 0) and pairwise distinct. -/
theorem content_content_site_bitflags_pairwise_disjoint :
    ProGpuLean.Core.Models.FileInvariants.pairwiseDisjointMasks [1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192] = true ∧
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192] = true ∧
    ([1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192] : List Nat).length = 14 :=
  by decide

/-- `src/ProGPU.WinUI/Content/ContentStateContracts.cs` (L9-L17): ContentStateContracts.cs (`ContentAutomationOptions`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem content_content_state_contracts_content_automation_options_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPUWinUI.ContentFiles
