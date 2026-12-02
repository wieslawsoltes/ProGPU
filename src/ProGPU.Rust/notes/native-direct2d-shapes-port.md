# Portable Direct2D geometry objects

`NativeDirect2dGeometry` owns the original path, rectangle, ellipse, rounded
rectangle, ordered group or transformed source. Group recording preserves the
selected group fill and the child figure and flag stream. The curved primitives
retain the original double control construction and analytic local-space fill.
Accurate rectangle bounds, perimeter, point position and triangle order use the
source rectangle kernels.

Rectangle comparison retains convex containment and separating-axis contact.
The orthogonal Boolean path keeps the bounded grid and component order. The
affine path keeps split parameter capacities, its own tolerances and first-turn
boundary order. Rectangle-owned paths use the shared outline arrangement where
the source selects it.

A positive-width explicit solid Normal rectangle stroke uses the original
ordered spine. Intrinsic transforms are applied before widening in that branch,
and the caller world transform applies afterward. The default positive-diagonal
direct transformed rectangle emits the original 26-line open winding figure,
with a winding-only zero-width result. The portable transformed geometry
retains its selection gates for other component types and frames.

| Source at main 8ba5a217d | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_compat.cpp` | `b3f10ce00cefb76e62ec468f0af9ad238a1e83034cf40689b508f7485f5ee8b8` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_core.cpp` | `de91318aaa4a261b03925e294643c29fc6da6fddbf0ee25145ca4d7780ee0ccd` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_ellipse.cpp` | `62e7e4cdfc8e4686de8788190e1ab9ebdcc54c46a9efca318579a01d63402acb` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_rounded_rectangle.cpp` | `1cc7f84cbe680e8b731cd8d1f314cbbef551e990c16e181fbfa399da69a22d76` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_geometry_group.cpp` | `e2b98d7f23fdb901ee1c5b1480eb9acd44b39cdf693f4c023343bbb68cde505b` |

Implementation and source formatting only. Exact source transcripts, full
provider pixels and performance qualification remain pending.
