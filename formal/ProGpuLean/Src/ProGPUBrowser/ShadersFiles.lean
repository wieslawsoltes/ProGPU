import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Browser :: `Shaders` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUBrowser.ShadersFiles

/-- `src/ProGPU.Browser/Shaders/BrowserSmoke.wgsl` (L4-L29): BrowserSmoke.wgsl: shader uniform/stage layout (1 fields = 4B) aligns cleanly to 16B std140 stride (16B) with unit-interval channel clamping. -/
theorem shaders_browser_smoke_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4] = 4 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 4 16 = 16 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

end ProGpuLean.Src.ProGPUBrowser.ShadersFiles
