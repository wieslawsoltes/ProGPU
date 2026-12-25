import ProGpuLean.Core.Models.NativeAndRustUnits

/-!
  # ProGpuLean.Src.ProGPURust.Browser.Root
-/

namespace ProGpuLean.Src.ProGPURust.Browser.Root
open ProGpuLean.Core.Models.NativeAndRustUnits

def gpuQueueSubmit (d : GpuQueueDiag) : GpuQueueDiag :=
  let p := d.pending + 1
  { submitted := d.submitted + 1, completed := d.completed, pending := p, maxPending := max d.maxPending p }

def gpuQueueComplete (d : GpuQueueDiag) (seq : Nat) : GpuQueueDiag :=
  if seq ≤ d.submitted && seq > d.completed then
    let delta := seq - d.completed
    { d with completed := seq, pending := d.pending - delta }
  else d

theorem rust_browser_queue_diag_conservation (d : GpuQueueDiag) (seq : Nat) (hinv : d.inv) :
    (gpuQueueSubmit d).inv ∧ (gpuQueueComplete d seq).inv := by
  rcases hinv with ⟨hsum, hmax⟩
  constructor
  · unfold gpuQueueSubmit GpuQueueDiag.inv; dsimp only; omega
  · unfold gpuQueueComplete GpuQueueDiag.inv
    split
    · rename_i hcond
      simp only [Bool.and_eq_true, decide_eq_true_eq] at hcond
      dsimp only; omega
    · exact ⟨hsum, hmax⟩

/-- Browser WebGPU canonical shader inventory count conservation (`base + gamingShaders`). -/
def canonicalBrowserShaderCount (baseCount gamingCount : Nat) : Nat :=
  baseCount + gamingCount

theorem rust_browser_canonical_shader_inventory_count :
    canonicalBrowserShaderCount 50 3 = 53 ∧
    ∀ b g, canonicalBrowserShaderCount b g ≥ b := by
  refine ⟨rfl, ?_⟩
  intro b g
  unfold canonicalBrowserShaderCount
  omega

end ProGpuLean.Src.ProGPURust.Browser.Root
