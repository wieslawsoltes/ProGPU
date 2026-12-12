# Extending ProGPU-Lean to New Shaders, Text Passes & Engines

`ProGPU-Lean` is modular and designed to grow across ProGPU's 127 WGSL shaders and 29 Rust modules:

1. **Add a Lean 4 module** under `formal/ProGpuLean/<Area>/<Module>.lean` (e.g., `Shaders/HitTesting.lean`, `Shaders/RayTracingBvh.lean`, `Text/LineBreak.lean`, `Vector/StrokeCoverage.lean`) and import it in `formal/ProGpuLean.lean`.
2. **Register laws** in `formal/ProGpuLean/Registry.lean` (keep chunks ≤ 15 entries for sub-second Lean elaboration).
3. **Add source anchors** in `formal/contracts.json` for every struct size, WGSL constant, or `@binding` slot referenced by your module.
4. **Expose oracle commands** in `formal/Oracle.lean`, add vectors in `formal/tools/verify.py`, and add differential checks in `src/ProGPU.Rust/tests/lean_formal_differential.rs`.

Then run:

```bash
python3 formal/tools/verify.py --all --write-laws
```
