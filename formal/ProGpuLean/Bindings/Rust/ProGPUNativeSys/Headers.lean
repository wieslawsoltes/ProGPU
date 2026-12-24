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

end ProGpuLean.Bindings.Rust.ProGPUNativeSys.Headers
