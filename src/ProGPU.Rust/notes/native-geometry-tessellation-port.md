# Neutral native geometry tessellation

`NativeGeometryPath` tessellates its actual normalized filled outline after
the world transform. `NativeRecordedPath` applies the generation's captured
fill mode. The smallest enclosing positive contour owns each negative hole.
Holes sort by their original descending rightmost X comparison, with the
order between equal sort keys left unspecified as in the source.

The bridge retains the original rightmost/lower anchor, nearest nonnegative
horizontal crossing, coordinate tolerance and duplicate topological endpoints.
The tessellator removes consecutive duplicates and collinear vertices in
source order, then clips the first admitted ear. The complete result is checked
against the native count limit. `tessellate_into` preserves the Direct2D
caller-sink prefix and reports the full required count on a short destination.

Source at main `8ba5a217d` is `src/ProGPU.Native/src/Geometry/progpu_native_path_core.cpp`,
SHA-256 `3a295ca88eb27043303be61820760c503f4503e9d92f07926182dc75b4e9d535`.
Caller prefix publication follows `CallerTessellationSink` in
`src/ProGPU.Native/src/Direct2D/progpu_native_direct2d.cpp`.

Implementation and source formatting only. Exact triangle transcripts and
cross-provider and performance qualification remain pending.
