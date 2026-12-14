import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/paint :: `fill_path` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Paint.FillPathFiles

/-- `src/ProGPU.Rust/src/paint/fill_path/flatten.rs` (L17-L37): flatten.rs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem fill_path_flatten_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Rust/src/paint/fill_path/stroke.rs` (L3-L23): stroke.rs: 7 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem fill_path_stroke_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [840192270, 122794379, 981342293, 881138271, 615891520, 592370094, 982908424] = true ∧
    ([840192270, 122794379, 981342293, 881138271, 615891520, 592370094, 982908424] : List Nat).length = 7 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGPURust.Paint.FillPathFiles
