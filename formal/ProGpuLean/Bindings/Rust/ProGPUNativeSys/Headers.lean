/-!
  # ProGpuLean.Bindings.Rust.ProGPUNativeSys.Headers
-/

namespace ProGpuLean.Bindings.Rust.ProGPUNativeSys.Headers

def wgpuNativeSTypes : List Nat :=
  [0x30001, 0x30002, 0x30003, 0x30004, 0x30005, 0x30006, 0x30007, 0x30008, 0x30009, 0x3000A, 0x3000B]

theorem wgpu_native_stype_extension_range_disjoint :
    wgpuNativeSTypes.length = 11 ∧
    wgpuNativeSTypes.Nodup ∧
    wgpuNativeSTypes.all (fun v => v / 65536 == 3 && 0x30000 < v && v < 0x7FFFFFFF) = true := by
  decide

def wgpuNativeFeatureMemoryDecorationVolatile : Nat := 0x30040
def wgpuNativeFeaturePassthroughShaders : Nat := 0x30041

/-- `bindings/rust/progpu-native-sys/headers/wgpu.h`: `WGPUNativeFeature_PassthroughShaders`
    (`0x00030041`) occupies the native extension band strictly above `MemoryDecorationVolatile`
    (`0x00030040`) and disjoint from all `WGPUNativeSType` discriminants. -/
theorem wgpu_native_passthrough_feature_disjoint :
    wgpuNativeFeaturePassthroughShaders = wgpuNativeFeatureMemoryDecorationVolatile + 1 ∧
    wgpuNativeFeaturePassthroughShaders / 65536 = 3 ∧
    wgpuNativeFeaturePassthroughShaders < 0x7FFFFFFF ∧
    wgpuNativeFeaturePassthroughShaders ∉ wgpuNativeSTypes := by
  decide

end ProGpuLean.Bindings.Rust.ProGPUNativeSys.Headers
