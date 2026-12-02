# Native path recorder and imports

`NativePathRecorder` uses the actual neutral query geometry as its private open
recording. It latches the first failed operation and publishes a closed owner
only after the last figure ends. The recorder keeps Alternate and Winding fill
modes, open and closed figures, filled and hollow figures, native stroke flag
state, complete explicit curve records, and a public segment count with one
additional slot for every closed figure.

`NativeRecordedPath` imports canonical filled, stroked, and explicit query
sources. Fill import retains endpoint discontinuities and exact contour closes.
Stroke import keeps the source's outgoing smooth join inventory, including the
closed seam. Complete query import preserves the explicit partition. Center arc
records split in the original float frame. Caller-defined endpoint arcs retain
their sweep, large-arc bit, rotation and radii until the neutral query resolves
their original cubics. Zero-radius arcs keep their line-equivalent endpoints.
Ordinary bounds, containment and stroke queries consume this same owned path.

| Source under `src/ProGPU.Native/src/Geometry` | SHA-256 |
| --- | --- |
| `progpu_native_path_builder.cpp` | `bf25452b5bbf984b9d54f15f0e462dab5cf575bde8620bfc8515f6ef8f4d5957` |
| `progpu_native_geometry_primitives.cpp` | `1d80cac4db6a5d01b81a09d815c38ed1bce87a38693f31c181b5ed9afa752f96` |

Source formatting only. Original state, numerical, source and performance
qualification remain for the validation phase.
