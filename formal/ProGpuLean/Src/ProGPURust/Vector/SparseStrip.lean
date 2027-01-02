/-!
# ProGPU.Rust Sparse-Strip Vector Renderer Proofs

Machine-checked invariants for `src/ProGPU.Rust/src/vector/sparse_strip.rs`:
1. Single-pass clear-color premultiplication `c * a / 255` stays bounded in `[0, a]`,
   and counterexample witness proving that pre-multiplying `clear_rgb` on the host before
   `SparseStripCompute.wgsl` premultiplies again strictly under-exposes semi-transparent clears.
2. `block_totals` storage allocation `max(256, ceil(maxTileSegs / 256))` covers every
   prefix-scan workgroup index `wg < ceil(maxTileSegs / 256)`.
-/

namespace ProGpuLean.Src.ProGPURust.Vector.SparseStrip

/-- Single-pass premultiplied channel `(c * a) / 255`. -/
def premulChannel (c a : Nat) : Nat := (c * a) / 255

/-- `block_totals` entry count matching `max(256, (maxTileSegs + 255) / 256)`. -/
def blockTotalsCapacity (maxTileSegs : Nat) : Nat :=
  max 256 ((maxTileSegs + 255) / 256)

/-- `sparse_strip.rs`: single-pass premultiplication keeps `premul(c, a) ≤ a`,
    double-premultiplication strictly darkens mid-alpha (`c=200, a=128`: `50 < 100`),
    and `block_totals` capacity always covers every scan block with at least 256 entries. -/
theorem rust_sparse_strip_straight_clear_premul_and_block_totals
    (c a maxTileSegs : Nat) (hc : c ≤ 255) :
    premulChannel c a ≤ a ∧
    premulChannel (premulChannel 200 128) 128 < premulChannel 200 128 ∧
    256 ≤ blockTotalsCapacity maxTileSegs ∧
    (maxTileSegs + 255) / 256 ≤ blockTotalsCapacity maxTileSegs := by
  unfold premulChannel blockTotalsCapacity
  have hmul : c * a ≤ 255 * a := Nat.mul_le_mul_right a hc
  refine ⟨by omega, by decide, by omega, by omega⟩

end ProGpuLean.Src.ProGPURust.Vector.SparseStrip
