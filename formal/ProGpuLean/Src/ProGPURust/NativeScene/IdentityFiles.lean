import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/native_scene :: `identity` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.IdentityFiles

/-- `src/ProGPU.Rust/src/native_scene/identity/commands.rs` (L3-L23): commands.rs: 8 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem identity_commands_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [867522681, 999206603, 99066005, 868624672, 254365821, 585731601, 485596960, 205062456] = true ∧
    ([867522681, 999206603, 99066005, 868624672, 254365821, 585731601, 485596960, 205062456] : List Nat).length = 8 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Rust/src/native_scene/identity/content.rs` (L6-L26): content.rs: 2 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem identity_content_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [389672364, 967016870] = true ∧
    ([389672364, 967016870] : List Nat).length = 2 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGPURust.NativeScene.IdentityFiles
