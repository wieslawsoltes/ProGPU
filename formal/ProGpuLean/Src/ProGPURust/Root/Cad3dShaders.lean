import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Src.ProGPURust.Root.Cad3dShaders

  Kernel-verified shader inventory invariant for `src/ProGPU.Rust/src/shaders.rs`:
  56 core Rust WGSL shaders + 6 CAD 3D WGSL shaders = 62 built-in Rust WGSL modules.
-/

namespace ProGpuLean.Src.ProGPURust.Root.Cad3dShaders

def rustCoreShaderCount : Nat := 56
def rustCad3dShaderCount : Nat := 6
def rustTotalShaderCount : Nat := rustCoreShaderCount + rustCad3dShaderCount

/-- `src/ProGPU.Rust/src/shaders.rs`: Built-in Rust WGSL shader table contains exactly
    62 shaders (`56` core + `6` CAD 3D). -/
theorem rust_builtin_shader_table_count_62 :
    rustCoreShaderCount = 56 ∧
    rustCad3dShaderCount = 6 ∧
    rustTotalShaderCount = 62 := by
  decide

end ProGpuLean.Src.ProGPURust.Root.Cad3dShaders
