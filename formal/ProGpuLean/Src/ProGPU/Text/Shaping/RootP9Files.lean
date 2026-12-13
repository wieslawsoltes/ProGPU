import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Text.Shaping :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPU.Text.Shaping.RootP9Files

/-- `src/ProGPU.Text.Shaping/OpenTypeGdefPolicy.cs` (L7-L32): OpenTypeGdefPolicy.cs (`OpenTypeGdefPolicy` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem open_type_gdef_policy_open_type_gdef_policy_type_contract (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [771991728] = true ∧
    ([771991728] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.Text.Shaping/ShapingContracts.cs` (L116-L130): ShapingContracts.cs: 8 extracted bitflag masks are pairwise disjoint (m_i &&& m_j = 0) and pairwise distinct. -/
theorem shaping_contracts_bitflags_pairwise_disjoint :
    ProGpuLean.Core.FileInvariants.pairwiseDisjointMasks [1, 2, 4, 8, 16, 32, 64, 128] = true ∧
    ProGpuLean.Core.FileInvariants.allDistinctNat [1, 2, 4, 8, 16, 32, 64, 128] = true ∧
    ([1, 2, 4, 8, 16, 32, 64, 128] : List Nat).length = 8 :=
  by decide

end ProGpuLean.Src.ProGPU.Text.Shaping.RootP9Files
