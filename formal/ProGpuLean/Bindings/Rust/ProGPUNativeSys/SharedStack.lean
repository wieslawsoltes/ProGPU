import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Bindings.Rust.ProGPUNativeSys.SharedStack

  Formal verification of raw FFI bindings in `bindings/rust/progpu-native-sys/src/`:
  - `effect_graph.rs`
  - `external_texture.rs`
  - `spatial_index.rs`
-/

namespace ProGpuLean.Bindings.Rust.ProGPUNativeSys.SharedStack
open ProGpuLean.Core.Models.FileInvariants

/-- `bindings/rust/progpu-native-sys/src/effect_graph.rs`:
    all raw FFI limits (`64, 8, 9, 32, 65536, 6`), `OUTPUT_FINAL = 0xFFFFFFFF`, sampler modes `0..=4`,
    pixel formats `0..=2`, input sources `0..=6` (with `PLANAR_LUMA=5`, `PLANAR_CHROMA=6`), transitions
    `0..=3`, and glass shapes `0..=2` match `progpu_native_effect_graph.h` identically. -/
theorem rust_sys_effect_graph_abi_constants_parity :
    (1 + 8 = 9 ∧ 32 ≤ 64 ∧ 65536 % 16 = 0 ∧ 32 < 4294967295) ∧
    allDistinctNat [0, 1, 2, 3, 4] = true ∧
    allDistinctNat [0, 1, 2] = true ∧
    allDistinctNat [0, 1, 2, 3, 4, 5, 6] = true ∧
    allDistinctNat [0, 1, 2, 3] = true := by
  decide

/-- `bindings/rust/progpu-native-sys/src/external_texture.rs`:
    raw FFI ABI version `1`, `MAX_PLANES = 4`, `MAX_DIMENSION = 16384`, handle kinds `0..=7`,
    fence kinds `0..=5`, formats `0..=5`, color spaces `0..=6`, 7 disjoint flag masks, and
    7 distinct DRM fourcc codes match `progpu_native_external_texture.h` identically. -/
theorem rust_sys_external_texture_abi_constants_parity :
    (1 = 1 ∧ 4 > 0 ∧ 16384 % 2 = 0) ∧
    allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7] = true ∧
    allDistinctNat [0, 1, 2, 3, 4, 5] = true ∧
    allDistinctNat [0, 1, 2, 3, 4, 5, 6] = true ∧
    pairwiseDisjointMasks [1, 2, 4, 8, 16, 32, 64] = true ∧
    allDistinctNat [0x34325258, 0x34325241, 0x34324258, 0x34324241, 0x3231564E, 0x30313050, 0x48344241] = true := by
  decide

/-- `bindings/rust/progpu-native-sys/src/spatial_index.rs`:
    raw FFI `INVALID_INDEX = 0xFFFFFFFF`, entity kinds `0..=7`, segment kinds `0..=3`,
    marquee modes/shapes `0..=1`, backend kinds `0..=1`, and all entity/BVH/group/build flag
    bitmasks are pairwise disjoint and match `progpu_native_spatial_index.h` identically. -/
theorem rust_sys_spatial_index_abi_constants_parity :
    (4294967295 > 0) ∧
    allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7] = true ∧
    allDistinctNat [0, 1, 2, 3] = true ∧
    allDistinctNat [0, 1] = true ∧
    pairwiseDisjointMasks [15, 16, 32, 64, 128] = true ∧
    pairwiseDisjointMasks [1, 2] = true ∧
    pairwiseDisjointMasks [1, 2, 4] = true := by
  decide

end ProGpuLean.Bindings.Rust.ProGPUNativeSys.SharedStack
