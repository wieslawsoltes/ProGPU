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

end ProGpuLean.Bindings.Rust.ProGPUNativeSys.Root
