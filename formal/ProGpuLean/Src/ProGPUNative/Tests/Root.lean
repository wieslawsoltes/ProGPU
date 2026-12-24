/-!
  # ProGpuLean.Src.ProGPUNative.Tests.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Tests.Root

-- 6. src/ProGPU.Native/tests (`progpu_native_dawn_contract_tests.cpp:L118-181`)
def dawnFlagPopcount3 (m : Nat) : Nat := (m % 2) + ((m / 2) % 2) + ((m / 4) % 2)

def dawnOptionsFlagsValid (flags : Nat) : Bool :=
  (flags / 16 == 0) && (dawnFlagPopcount3 (flags % 8) ≤ 1)

theorem native_tests_dawn_flags_rejects_high_bit_and_multi_fallback :
    dawnOptionsFlagsValid (2 ^ 63) = false ∧
    dawnOptionsFlagsValid 3 = false ∧
    dawnOptionsFlagsValid 0 = true ∧
    dawnOptionsFlagsValid 8 = true := by
  decide

end ProGpuLean.Src.ProGPUNative.Tests.Root
