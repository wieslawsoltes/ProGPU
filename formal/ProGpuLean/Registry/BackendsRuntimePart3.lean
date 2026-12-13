import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsBackendsRuntimePart3 : List LawEntry := [
  { theoremName := "ProGpuLean.Runtime.dupenv_slice_nonempty_and_bounded"
    subsystem   := "Runtime/WindowsPath"
    sourceFile  := "src/ProGPU.Rust/windows-path/src/lib.rs"
    sourceLines := "L206-L227"
    summary     := "narrow_environment _dupenv_s guard (2 <= len <= isize::MAX) guarantees non-empty NUL-stripped slice in bounds." },
  { theoremName := "ProGpuLean.Runtime.browser_writer_grow_rejects_over_64mib"
    subsystem   := "Runtime/BrowserNpm"
    sourceFile  := "src/ProGPU.Native/browser/npm/scene.js"
    sourceLines := "L6-L63"
    summary     := "Browser typed scene Writer.grow rejects payloads exceeding the 64 MiB transport limit." },
  { theoremName := "ProGpuLean.Runtime.browser_writer_grow_sufficient_and_bounded"
    subsystem   := "Runtime/BrowserNpm"
    sourceFile  := "src/ProGPU.Native/browser/npm/scene.js"
    sourceLines := "L58-L63"
    summary     := "Browser Writer.grow doubling capacity always accommodates length + size while staying <= 64 MiB." },
  { theoremName := "ProGpuLean.Runtime.gradient_stops_valid_bounds"
    subsystem   := "Runtime/BrowserNpm"
    sourceFile  := "src/ProGPU.Native/browser/npm/scene.js"
    sourceLines := "L42-L50"
    summary     := "Browser linearGradient brush enforces 2..=65536 monotone ordered stops in [0, 1]." },
  { theoremName := "ProGpuLean.Runtime.dx12_rid_windows_only"
    subsystem   := "Packaging/NuGet"
    sourceFile  := "src/ProGPU.Backend.Dx12/buildTransitive/ProGPU.Backend.Dx12.targets"
    sourceLines := "L1-L12"
    summary     := "ProGPU.Backend.Dx12 transitive targets stage native DXC payloads exclusively on win-x64 and win-arm64." },
  { theoremName := "ProGpuLean.Runtime.binary_compat_opt_in_requires_payload"
    subsystem   := "Packaging/NuGet"
    sourceFile  := "src/ProGPU.BinaryCompatibility/build/ProGPU.BinaryCompatibility.targets"
    sourceLines := "L1-L15"
    summary     := "ProGPU.BinaryCompatibility enforces SkiaSharp.dll payload presence when opted in and stays inert otherwise." },
  { theoremName := "ProGpuLean.DirectManaged.android_scroll_density_pos_and_precise_iff"
    subsystem   := "Platform/Android"
    sourceFile  := "src/ProGPU.Android/AndroidScrollDeltaPolicy.cs"
    sourceLines := "L14-L36"
    summary     := "AndroidScrollDeltaPolicy normalizes non-positive density to 1 and sets IsPrecise iff dx!=0 or dy!=0." },
  { theoremName := "ProGpuLean.DirectManaged.native_sdk_archive_only_policy"
    subsystem   := "Packaging/NuGet"
    sourceFile  := "src/ProGPU.Native.Sdk/ProGPU.Native.Sdk.csproj"
    sourceLines := "L3-L11"
    summary     := "ProGPU.Native.Sdk packs static archives only without managed build output or dynamic libraries." },
  { theoremName := "ProGpuLean.DirectManaged.ios_scroll_norm_unit_when_imprecise"
    subsystem   := "Platform/iOS"
    sourceFile  := "src/ProGPU.iOS/IosIndirectScrollPolicy.cs"
    sourceLines := "L9-L21"
    summary     := "IosIndirectScrollPolicy normalizes non-zero imprecise scroll deltas to +-1 and preserves precise values." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_browser_readback_row_256_aligned"
    subsystem   := "Native/Browser"
    sourceFile  := "src/ProGPU.Native/browser/progpu_native_browser_evidence.cpp"
    sourceLines := "L146-L148"
    summary     := "Browser readback row_bytes is 256-byte aligned and tightly encloses width*4." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_browser_queue_diag_conservation"
    subsystem   := "Rust/Browser"
    sourceFile  := "src/ProGPU.Rust/browser/diagnostics.mjs"
    sourceLines := "L32-L38"
    summary     := "Browser GPU queue diagnostics conserve completed + pending = submitted under out-of-order completions." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_shader_toy_redaction_preserves_byte_length"
    subsystem   := "Rust/ShaderToy"
    sourceFile  := "src/ProGPU.Rust/src/shader_toy/glsl.rs"
    sourceLines := "L142-L195"
    summary     := "GLSL declaration redaction with ASCII spaces preserves exact source byte length without underflow." }
]

end ProGpuLean.Registry
