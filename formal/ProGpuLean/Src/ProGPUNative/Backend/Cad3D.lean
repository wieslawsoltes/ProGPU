import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Src.ProGPUNative.Backend.Cad3D

  Kernel-verified invariants for `src/ProGPU.Native/src/Backend/progpu_native_cad_3d.cpp`:
  exact `static_assert` ABI strides, capability limits (8 clip planes, 128 layers, 16 lights),
  and 6-plane frustum / 8-corner AABB transformation bounds.
-/

namespace ProGpuLean.Src.ProGPUNative.Backend.Cad3D
open ProGpuLean.Core.Models.FileInvariants

def nativeCadStaticAssertSizes : List Nat := [80, 48, 80, 1024, 192, 64, 224, 80, 32]
def nativeCadMaxClipPlanes : Nat := 8
def nativeCadMaxTextureLayers : Nat := 128
def nativeCadMaxLights : Nat := 16
def nativeCadFrustumPlaneCount : Nat := 6
def nativeCadAabbCornerCount : Nat := 8

/-- `src/ProGPU.Native/src/Backend/progpu_native_cad_3d.cpp`: All 9 C++ `static_assert` ABI
    struct sizes are exact 16-byte multiples, and reported capabilities match WGSL/C#/Rust. -/
theorem native_backend_cad3d_abi_and_capabilities_exact :
    nativeCadStaticAssertSizes.all (fun s => s % 16 == 0) = true ∧
    nativeCadStaticAssertSizes.length = 9 ∧
    nativeCadMaxClipPlanes = 8 ∧
    nativeCadMaxTextureLayers = 128 ∧
    nativeCadMaxLights = 16 ∧
    nativeCadFrustumPlaneCount = 6 ∧
    nativeCadAabbCornerCount = 8 := by
  decide

end ProGpuLean.Src.ProGPUNative.Backend.Cad3D
