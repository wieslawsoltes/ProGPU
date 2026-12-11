import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsSamplesTestsBench : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.cosmicWaves_smoothstep_bug_and_fix"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Samples/Shaders/CosmicWaves.wgsl"
    sourceLines := "L18-L19"
    summary     := "Proves smoothstep(60, 58) is WGSL UB and 1 - smoothstep(58, 60) is strictly valid." },
  { theoremName := "ProGpuLean.Shaders.raymarch_bounded_steps"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Samples/Shaders/RaymarchedTorus.wgsl"
    sourceLines := "L1-L70"
    summary     := "RaymarchedTorus sphere-tracing loop terminates within 80 bounded steps." },
  { theoremName := "ProGpuLean.Shaders.binaryGlyphVisitTrace_lane_bounds"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Tests/Shaders/BinaryGlyphVisitTrace.wgsl"
    sourceLines := "L1-L40"
    summary     := "BinaryGlyphVisitTrace caps visits at < 70 so 2-word records stay strictly within the 143-word lane stride." },
  { theoremName := "ProGpuLean.DirectManaged.backend_tests_frame_insets_valid_nonneg_sums"
    subsystem   := "Tests/Backend"
    sourceFile  := "src/ProGPU.Backend.Tests/PortableWindowFrameInsetsTests.cs"
    sourceLines := "L30-L60"
    summary     := "Valid PortableWindowFrameInsets have non-negative sides and non-negative horizontal/vertical sums." },
  { theoremName := "ProGpuLean.DirectManaged.benchmarks_stereo_interleave_disjoint_in_bounds"
    subsystem   := "Benchmarks"
    sourceFile  := "src/ProGPU.Native.Benchmarks/Pcm16SimdBenchmark.cs"
    sourceLines := "L144-L166"
    summary     := "Stereo PCM16 interleave maps frame i to disjoint in-bounds indices 2i and 2i+1." },
  { theoremName := "ProGpuLean.DirectManaged.managed_sample_dims_positive_and_exact_half"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Native.ManagedSample/Program.cs"
    sourceLines := "L32-L37"
    summary     := "ManagedSample software qualification halves 640x360 cleanly to positive 320x180." },
  { theoremName := "ProGpuLean.DirectManaged.activity_monitor_si_decimals_bounded"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.ActivityMonitor/Presentation/ActivityMetricFormatter.cs"
    sourceLines := "L7-L20"
    summary     := "ActivityMetricFormatter always selects decimal precision in {0, 1, 2}." },
  { theoremName := "ProGpuLean.DirectManaged.samples_android_media_lifecycle_balanced"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.Android/Program.cs"
    sourceLines := "L27-L45"
    summary     := "Android sample media registration is idempotent on launch and clears on destroy." },
  { theoremName := "ProGpuLean.DirectManaged.samples_avalonia_percentile_indices_valid"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.Avalonia/AvaloniaSampleBenchmark.cs"
    sourceLines := "L603-L635"
    summary     := "Benchmark percentile linear interpolation keeps lowerIndex <= upperIndex < count." },
  { theoremName := "ProGpuLean.DirectManaged.samples_browser_worklet_gain_nonneg"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.Browser/wwwroot/progpu-audio-worklet-smoke.js"
    sourceLines := "L11-L44"
    summary     := "AudioWorklet smoke processor clamps configured gain to finite non-negative values." },
  { theoremName := "ProGpuLean.DirectManaged.samples_desktop_rgba_size_and_counts"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.Desktop/NativeRepresentativeSceneSample.cs"
    sourceLines := "L15-L67"
    summary     := "Representative scene enforces exact 192x128x4=98304 RGBA bytes and DrawCount <= CommandCount." },
  { theoremName := "ProGpuLean.DirectManaged.samples_uno_frame_delta_bounded"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.Uno/ProGPU.Samples.Uno/MainPage.xaml.cs"
    sourceLines := "L59-L78"
    summary     := "Uno sample clamps stalled frame deltas > 100ms to 16ms." },
  { theoremName := "ProGpuLean.DirectManaged.samples_ios_release_device_is_pure_aot"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.iOS/ProGPU.Samples.iOS.csproj"
    sourceLines := "L4-L20"
    summary     := "iOS sample disables interpreter on Release ios-arm64 device builds for pure AOT." },
  { theoremName := "ProGpuLean.DirectManaged.tests_headless_adler32_pack_lossless"
    subsystem   := "Tests/Headless"
    sourceFile  := "src/ProGPU.Tests.Headless/PngEncoder.cs"
    sourceLines := "L129-L139"
    summary     := "RFC 1950 Adler-32 mod 65521 keeps s1,s2 < 65536 for lossless 16-bit hi/lo packing." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_tests_dawn_flags_rejects_high_bit_and_multi_fallback"
    subsystem   := "Native/Tests"
    sourceFile  := "src/ProGPU.Native/tests/progpu_native_dawn_contract_tests.cpp"
    sourceLines := "L118-L181"
    summary     := "Dawn contract flag oracle rejects unknown high bit 1<<63 and multi-fallback combinations." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_tests_ray_tracing_luma_bounds"
    subsystem   := "Rust/Tests"
    sourceFile  := "src/ProGPU.Rust/tests/ray_tracing.rs"
    sourceLines := "L73-L81"
    summary     := "RGB8 ray-tracing test luma (r+g+b)/3 never overflows u16 and lies in [min, max] subset [0, 255]." }
]

end ProGpuLean.Registry
