# Portable Direct2D factory geometry objects

The Rust factory owns rectangle, rounded-rectangle, ellipse, path, transformed and grouped geometry resources. A path has one exclusive sink. A successful close publishes the complete original recording to the same owner. Closing after an error preserves the first recording error, and releasing an unclosed sink retires that recording. Path streaming retains the original fill mode, figure boundaries, flags and segment types and keeps the receiving sink's close operation independent.

Transformed geometry retains its actual source and matrix, including a path that closes later. Geometry groups preflight each factory and original transformed-source depth before capturing child figures. Group lookup returns the retained child handles in source order. The same completed geometry feeds retained fill, stroke and geometric layer-mask recording through the target's normal failure latch.

| Original source | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_compat.cpp` | `b3f10ce00cefb76e62ec468f0af9ad238a1e83034cf40689b508f7485f5ee8b8` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_path.cpp` | `0a48736187ec23966a7a11f3f7d0e4b693d0bf3f1748d1453963b8591aad02f8` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_geometry_group.cpp` | `e2b98d7f23fdb901ee1c5b1480eb9acd44b39cdf693f4c023343bbb68cde505b` |
| `src/ProGPU.Native/src/Geometry/progpu_native_path_builder.cpp` | `bf25452b5bbf984b9d54f15f0e462dab5cf575bde8620bfc8515f6ef8f4d5957` |

The original portable factory returns `E_NOTIMPL` for WIC, HWND, DXGI and DC render-target constructors. Source-provider pixels and Microsoft package and application qualification remain separate validation gates.
