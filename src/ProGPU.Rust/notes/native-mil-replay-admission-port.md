# Native MIL replay admission

The original native apply and replay switches were compared with the connected Rust channel and compiler. All 109 original apply variants and 24 original Draw, Push and Pop variants reach Rust dispatch. The managed-only legacy PushEffect payload keeps its original balanced scope behavior.

The six immediate fixed-shape commands now use one admission path. A static DrawRectangle empty sentinel validates its original resource owners and emits no paint. Animated rectangles and ellipses retain the generated field order, padding gates, and double radii through source clamping.

Ordinary fixed fills use the original local brush domain. The retained coverage record owns placement. Analytic rectangles and ellipses keep their original kind and radius fields. Asymmetric rounded rectangles share the original arc writer, and per-point GUIDELINE capture uses the original cubic writer. Pens remain in source order after fill.

Variable 3D commands now validate their complete payload framing before owner lookup. Typed material and camera dependencies retain the original admission order before numeric checks.

Explicit DrawGeometry rejects a zero geometry handle. Retained GeometryDrawing keeps its affirmative empty geometry case. Replay resolves the actual owner and geometry frame even when neither paint is selected. Retained path fills keep the original local brush domain, and their per-point guideline route checks the original contour admission before drawing fill or stroke.

The implementation phase used source formatting only. Backend pixels, original source applications and performance remain validation gates.
