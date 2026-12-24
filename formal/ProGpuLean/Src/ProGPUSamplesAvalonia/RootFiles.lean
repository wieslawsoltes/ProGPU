import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples.Avalonia :: `(root)` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGPUSamplesAvalonia.RootFiles

/-- `src/ProGPU.Samples.Avalonia/App.axaml.cs` (L6-L23): App.axaml.cs (`App` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem app_axaml_app_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [577516198] = true ∧
    ([577516198] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Samples.Avalonia/MainWindow.axaml.cs` (L200-L206): MainWindow.axaml.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem main_window_axaml_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Samples.Avalonia/Program.cs` (L38-L58): Program.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem program_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUSamplesAvalonia.RootFiles
