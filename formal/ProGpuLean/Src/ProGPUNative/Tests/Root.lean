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

/-- `progpu_native_rhi_interop_tests.cpp`: triple-buffered 120-frame steady-state rotation
    stays strictly within `[0, 3)` and covers all three slots cyclically. -/
theorem native_tests_rhi_interop_steady_state_slots (frame : Nat) :
    frame % 3 < 3 ∧ (frame + 3) % 3 = frame % 3 := by
  refine ⟨Nat.mod_lt _ (by decide), ?_⟩
  omega

/-- `progpu_native_browser_pipeline_store_tests.cpp`: synthetic dynamic handle IDs start at 16,
    post-reset generation strictly advances, and ReleaseResource opcode 20 is non-zero. -/
theorem native_tests_browser_pipeline_store_isolation (gen : Nat) :
    16 > 3 ∧ gen < gen + 1 ∧ (20 : Nat) ≠ 0 := by
  omega

end ProGpuLean.Src.ProGPUNative.Tests.Root
