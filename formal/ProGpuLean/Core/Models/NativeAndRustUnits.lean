/-!
  # ProGpuLean.Core.Models.NativeAndRustUnits
-/

namespace ProGpuLean.Core.Models.NativeAndRustUnits

-- 7. src/ProGPU.Rust/browser (`diagnostics.mjs:L32-38`)
structure GpuQueueDiag where
  submitted  : Nat
  completed  : Nat
  pending    : Nat
  maxPending : Nat
  deriving Repr, DecidableEq

def GpuQueueDiag.inv (d : GpuQueueDiag) : Prop :=
  d.completed + d.pending = d.submitted ∧ d.pending ≤ d.maxPending

end ProGpuLean.Core.Models.NativeAndRustUnits
