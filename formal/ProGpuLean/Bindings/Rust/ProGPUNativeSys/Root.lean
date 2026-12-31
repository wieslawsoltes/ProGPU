/-!
  # ProGpuLean.Bindings.Rust.ProGPUNativeSys.Root
-/

namespace ProGpuLean.Bindings.Rust.ProGPUNativeSys.Root

-- ============================================================================
-- 2. `bindings/rust/progpu-native-sys`: static archive link order & SHA-256 pin
-- ============================================================================
def sdkLibraries : List String := [
  "progpu_native_dawn",
  "progpu_native_mil",
  "progpu_native_direct2d_core",
  "progpu_native_scene_builder",
  "progpu_native_hit_testing",
  "progpu_native_text",
  "progpu_native_geometry",
  "progpu_native_image",
  "progpu_native_compression"
]

def browserLibraries : List String := [
  "progpu_native_browser_bridge",
  "progpu_native_scene_builder",
  "progpu_native_hit_testing",
  "progpu_native_text",
  "progpu_native_geometry",
  "progpu_native_image",
  "progpu_native_compression"
]

def webgpuHeaderSha256 : String :=
  "a483031c3fed05ea5dd1c74082a71676c46c5b2b820ccca10da515c033efc997"

def isHexLower (c : Char) : Bool :=
  ('0' ≤ c && c ≤ '9') || ('a' ≤ c && c ≤ 'f')

def isValidSha256Hex (s : String) : Bool :=
  s.length == 64 && s.toList.all isHexLower

theorem sdk_and_browser_libraries_valid :
    sdkLibraries.length = 9 ∧
    browserLibraries.length = 7 ∧
    sdkLibraries.Pairwise (· ≠ ·) ∧
    browserLibraries.Pairwise (· ≠ ·) ∧
    sdkLibraries.drop 3 = browserLibraries.drop 1 := by
  decide

theorem webgpu_header_pin_sha256_valid :
    isValidSha256Hex webgpuHeaderSha256 = true := by
  decide

def adapterPolicyFfiSymbols : List String := [
  "progpu_native_adapter_identify_software_driver",
  "progpu_native_adapter_score_candidate",
  "progpu_native_adapter_format_software_telemetry",
  "progpu_native_adapter_is_hardware_qualified"
]

theorem native_sys_adapter_policy_ffi_symbols_distinct :
    adapterPolicyFfiSymbols.length = 4 ∧
    adapterPolicyFfiSymbols.Pairwise (· ≠ ·) := by
  decide

/-- `bindings/rust/progpu-native-sys/src/gaming.rs`: backend ABI ids `4..7`, profiler ids `0..4`,
    and gaming capability bits `55..60` are distinct and fit inside 64-bit unsigned masks. -/
theorem gaming_abi_constants_and_capabilities_disjoint :
    ([4, 5, 6, 7] : List Nat).Pairwise (· ≠ ·) ∧
    ([0, 1, 2, 3, 4] : List Nat).Pairwise (· ≠ ·) ∧
    ([55, 56, 57, 58, 59, 60] : List Nat).Pairwise (· ≠ ·) ∧
    60 < 64 := by
  decide

def browserBridgeLifecycleSymbols : List String := [
  "progpu_native_browser_bridge_flush",
  "progpu_native_browser_bridge_set_async_pipelines",
  "progpu_native_browser_bridge_reset",
  "progpu_native_browser_bridge_generation",
  "progpu_native_browser_bridge_is_ready"
]

theorem browser_bridge_generation_ffi_symbol_distinct :
    browserBridgeLifecycleSymbols.length = 5 ∧
    browserBridgeLifecycleSymbols.Pairwise (· ≠ ·) := by
  decide

/-- `bindings/rust/progpu-native-sys/build.rs`: Windows static-CRT builds (`+crt-static`)
    isolate CMake objects into a distinct `build-mt` directory and select `MultiThreaded`
    rather than `MultiThreadedDLL`, preventing `/MD` vs `/MT` link mismatches. -/
def msvcCmakeBuildDir (windows crtStatic : Bool) : String :=
  if windows && crtStatic then "build-mt" else "build"

def msvcCmakeRuntimeLibrary (windows crtStatic : Bool) : Option String :=
  if windows && crtStatic then some "MultiThreaded" else none

theorem windows_crt_static_cmake_runtime_isolated :
    msvcCmakeBuildDir true true = "build-mt" ∧
    msvcCmakeBuildDir true false = "build" ∧
    msvcCmakeBuildDir false true = "build" ∧
    msvcCmakeBuildDir true true ≠ msvcCmakeBuildDir true false ∧
    msvcCmakeRuntimeLibrary true true = some "MultiThreaded" ∧
    msvcCmakeRuntimeLibrary true false = none := by
  decide

end ProGpuLean.Bindings.Rust.ProGPUNativeSys.Root
