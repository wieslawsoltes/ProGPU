import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry.Tooling
open ProGpuLean.Core.LawEntry

def laws : List LawEntry := [
  LawEntry.mk "ProGpuLean.Eng.Packaging.npm_wasm_magic_and_flat_name_valid" "Packaging/Npm" "eng/progpu-pack-npm.mjs" "L44-L95" "npm runtime pack validates WebAssembly v1 magic header and flat archive path without directory traversal.",
  LawEntry.mk "ProGpuLean.Eng.Packaging.nuget_runtime_closures_distinct_and_complete" "Packaging/NuGet" "eng/progpu-package-list.sh" "L128-L190" "Avalonia (11) and Drawing (14) NuGet runtime package closures have distinct entries containing Native.Sdk and BinaryCompatibility.",
  LawEntry.mk "ProGpuLean.Eng.WgpuHlsl.delinearize_linearize" "Shaders" "eng/wgpu-hlsl/README.md" "L1-L35" "Workgroup thread linearization is a bijection between 3D local invocation IDs and [0, W*H*D).",
  LawEntry.mk "ProGpuLean.Eng.WgpuHlsl.hlsl_zero_init_exact_partition" "Shaders" "eng/wgpu-hlsl/README.md" "L16-L35" "Distributed HLSL workgroup zero-initialization writes every array index by exactly one thread (race-free).",
  LawEntry.mk "ProGpuLean.Eng.WgpuHlsl.linearize_tid_lt" "Shaders" "eng/wgpu-hlsl/README.md" "L1-L35" "3D workgroup thread linearization tid = x + W*(y + H*z) always lies in [0, W*H*D)."
]

end ProGpuLean.Registry.Tooling
