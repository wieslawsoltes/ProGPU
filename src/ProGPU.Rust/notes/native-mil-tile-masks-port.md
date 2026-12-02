# Native MIL sampled geometry coverage

The sampled fill path reuses its lowered contours and Boolean program in the original vector mask chain. Appending a sampled shape preserves each inherited clip and rebases only the new leaf segment references. Rounded rectangles and ellipses retain their source arc records. Ordinary rectangular tile fills retain the separate source hit rectangle.

Per-point guideline fills copy the selected guideline resource into a coverage picture. The original source geometry remains available to input and the material uses independently expanded sampling support. Uniform guidelines update the actual material and mask origins once.

Sampled pens first collect the owned stroke bodies, caps, joins, and any filled degenerate outlines. Geometry groups publish one mask and one tile material across the painted union. The source hit view shares those same lowered records and their original clips. Inner tile paint stays in the render-only scope.

The implementation phase used source formatting only. Browser and native output, original producer pixels, and performance remain validation gates.
