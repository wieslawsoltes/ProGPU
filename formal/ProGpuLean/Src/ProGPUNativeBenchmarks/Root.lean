/-!
  # ProGpuLean.Src.ProGPUNativeBenchmarks.Root
-/

namespace ProGpuLean.Src.ProGPUNativeBenchmarks.Root

-- 16. src/ProGPU.Native.Benchmarks (`Pcm16SimdBenchmark.cs:L144-166`)
theorem benchmarks_stereo_interleave_disjoint_in_bounds (frame n : Nat) (h : frame < n) :
    frame * 2 < 2 * n ∧ frame * 2 + 1 < 2 * n ∧ frame * 2 ≠ frame * 2 + 1 := by
  omega

-- 17. src/ProGPU.Native.Benchmarks (`Program.cs` VROOOM_KILL & PGPR VK_KHR_pipeline_binary)
def validVrooomKillStages : List String :=
  ["draw", "vs", "setup", "bin", "hiz", "fs", "ds", "tex"]

def pgprMagic : Nat := 0x52504750

theorem benchmarks_vrooom_kill_stages_and_pgpr_magic_valid :
    validVrooomKillStages.length = 8 ∧
    validVrooomKillStages.Pairwise (· ≠ ·) ∧
    pgprMagic = 80 + 71 * 256 + 80 * 65536 + 82 * 16777216 := by
  decide

end ProGpuLean.Src.ProGPUNativeBenchmarks.Root
