# Original Mesh3D camera producers

Source: `src/ProGPU.WinUI/Controls/Viewport3D.cs`, SHA-256
`6a9e079f1e32dfed8294f760f1e5f177f0a814a2e3e8037205415933b49558b9`.

`mesh3d::ProjectionCamera`, `PerspectiveCamera`, `OrthographicCamera` and
`Camera` retain original defaults, raw properties, change decisions, atomic
SetView, LookAt, view and projection. Camera matrices use logical viewport aspect
independently of physical truncation/MSAA. The shared Mesh3D sample now consumes
both public camera producers instead of private hand-built camera matrices.

The view preserves Position + LookDirection before look-at subtraction and
inverse-transform-before-view order. Singular transforms leave the source view;
nonfinite/degenerate arithmetic remains explicit IEEE output, admitted separately
by the renderer. Perspective retains degree conversion order, original fov/near/
far/order rejection and positive-infinite-far branch. Orthographic width/aspect/
plane arithmetic has no extra domain clamp. The matrix formulas are independently
written mathematical expansion of the owned source's public System.Numerics
calls; no external runtime implementation was read or copied. Default-runtime
trig/normalization/inversion bit equivalence remains a later differential gate.

`CameraNavigation` ports initialization, ordered orbit/pan deltas, sign-only wheel
zoom, Shift/orthographic key panning, radius/width/pole clamps and atomic view
application. It reports real property-change and viewport-invalidation counts;
width changes outside ApplyCameraState reset navigation initialization exactly as
OnCameraChanged does. The host calls camera_changed for external property changes
or owner replacement.

`Viewport3DInput` consumes original focus, enablement, pointer and modifier
data. It preserves primary press order, secondary/orthographic pan, the four-pixel
drag threshold, first-move arbitration and cancellation. Region preview and
completion retain original window/crossing/fence semantics. A lasso samples at
one unit and preserves the original 4,096-slot truncation rule. Completed points
borrow the actual input buffer for the synchronous result. Focus and capture
requests use explicit host actions and GPU packets hold immutable cameras.

The winit Mesh3D gallery routes native events to the selected viewport and
reuses its retained scene and texture owners on camera updates. Winit button
events use the window event stream's current cursor position. Camera revisions
prepare on the next redraw. The browser gallery uses the same viewport and
camera controller with CSS logical coordinates. It acquires actual DOM pointer
capture during the press, tracks chorded buttons and cancels on capture loss or
blur. The canvas owns keyboard focus, and wheel events use the captured or
hovered viewport. Its synchronous input handle can receive events while a
WebGPU preparation is pending. A newer camera revision remains ready for the
next frame after preparation or resize. Windows source callback/event and
browser input qualification remain pending.

Independent XYZ and cofactor lanes use safe SIMD. Dependent reductions and
controller transitions preserve order. The input buffer is allocated once and
navigation uses O(1) work per event. Source formatting was the only execution.
Build, original pixels and package qualification remain pending.
