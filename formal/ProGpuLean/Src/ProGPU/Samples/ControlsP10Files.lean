import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples :: `Controls` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPU.Samples.ControlsP10Files

/-- `src/ProGPU.Samples/Controls/ShaderToyControl.cs` (L16-L36): ShaderToyControl.cs: 5 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_shader_toy_control_property_slot_precedence (s : ProGpuLean.Core.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [498393219, 646196842, 831868133, 429699012, 790817617] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

end ProGpuLean.Src.ProGPU.Samples.ControlsP10Files
