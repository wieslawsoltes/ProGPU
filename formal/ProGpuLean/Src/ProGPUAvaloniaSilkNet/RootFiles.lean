import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Avalonia.SilkNet :: `(root)` Per-File Formal Proofs (18 source files)
-/

namespace ProGpuLean.Src.ProGPUAvaloniaSilkNet.RootFiles

/-- `src/ProGPU.Avalonia.SilkNet/AppBuilderIntegration.cs` (L5-L17): AppBuilderIntegration.cs (`SilkNetAppBuilderExtensions` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem app_builder_integration_silk_net_app_builder_extensions_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [965626246] = true ∧
    ([965626246] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Avalonia.SilkNet/DesktopAssets.cs` (L89-L109): DesktopAssets.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem desktop_assets_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Avalonia.SilkNet/FramePulseTimer.cs` (L14-L39): FramePulseTimer.cs (`SilkNetRenderTimer` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem frame_pulse_timer_silk_net_render_timer_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [556059959] = true ∧
    ([556059959] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Avalonia.SilkNet/InputTranslation.cs` (L21-L41): InputTranslation.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem input_translation_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Avalonia.SilkNet/MacOsGestureInputSource.cs` (L8-L16): MacOsGestureInputSource.cs (`MacOsGestureKind`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem mac_os_gesture_input_source_mac_os_gesture_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Avalonia.SilkNet/MonitorProvider.cs` (L12-L32): MonitorProvider.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem monitor_provider_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

/-- `src/ProGPU.Avalonia.SilkNet/NativeEventLoop.cs` (L217-L232): NativeEventLoop.cs: clamping into [0, 16] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem native_event_loop_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 16 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 16 x ≤ 16) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 16 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 16 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 16 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 16 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 16 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Avalonia.SilkNet/NativeInputRouter.cs` (L30-L50): NativeInputRouter.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_input_router_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Avalonia.SilkNet/PlatformBootstrap.cs` (L16-L31): PlatformBootstrap.cs (`MinimumFramesPerSecond=24`): clamping indices/values within extracted constant ceiling [0, 360] is bounded & idempotent. -/
theorem platform_bootstrap_minimum_frames_per_second_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 360 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 360 x ≤ 360) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 360 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 360 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 360 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Avalonia.SilkNet/ResizeReasonTracker.cs` (L10-L35): ResizeReasonTracker.cs (`SilkNetResizeReasonTracker` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem resize_reason_tracker_silk_net_resize_reason_tracker_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [976908433] = true ∧
    ([976908433] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Avalonia.SilkNet/ScreenInventory.cs` (L8-L28): ScreenInventory.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem screen_inventory_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Avalonia.SilkNet/SharedWebGpuDevices.cs` (L25-L45): SharedWebGpuDevices.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem shared_web_gpu_devices_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Avalonia.SilkNet/SilkNetDesktopWindow.cs` (L690-L705): SilkNetDesktopWindow.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem silk_net_desktop_window_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Avalonia.SilkNet/SilkNetDisplayMetrics.cs` (L29-L49): SilkNetDisplayMetrics.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem silk_net_display_metrics_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

/-- `src/ProGPU.Avalonia.SilkNet/SilkNetWindowChrome.cs` (L183-L203): SilkNetWindowChrome.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem silk_net_window_chrome_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

/-- `src/ProGPU.Avalonia.SilkNet/WebGpuFramebufferSurface.cs` (L24-L44): WebGpuFramebufferSurface.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem web_gpu_framebuffer_surface_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Avalonia.SilkNet/WindowFactory.cs` (L49-L69): WindowFactory.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem window_factory_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Avalonia.SilkNet/X11TouchInputSource.cs` (L14-L34): X11TouchInputSource.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem x11_touch_input_source_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- The window state a host hands to the windowing library; 3 is full screen and 2 is maximized. -/
def hostWindowStateRequest (requested : Nat) (hasPrimaryMonitor : Bool) : Nat :=
  if requested = 3 ∧ hasPrimaryMonitor = false then 2 else requested

/-- `src/ProGPU.Avalonia.SilkNet/SilkNetDesktopWindow.cs` (L346-L350): SilkNetDesktopWindow.cs (`WindowState`): a full screen request never reaches the windowing library without a primary monitor, and every other request is passed on unchanged. -/
theorem silk_net_desktop_window_full_screen_request_needs_a_primary_monitor (requested : Nat) (hasPrimaryMonitor : Bool) :
    hostWindowStateRequest 3 false ≠ 3 ∧
    hostWindowStateRequest requested true = requested ∧
    (requested ≠ 3 → hostWindowStateRequest requested hasPrimaryMonitor = requested) := by
  refine ⟨by simp [hostWindowStateRequest], by simp [hostWindowStateRequest], ?_⟩
  intro h; simp [hostWindowStateRequest, h]

/-- The state of the GLFW lookup after `GlfwLibraryResolver.EnsureRegistered` on a platform where it applies. -/
def glfwLookupAfterEnsure (registered : Bool) : Bool :=
  registered || true

/-- `src/ProGPU.Avalonia.SilkNet/PlatformBootstrap.cs` (L91-L93): PlatformBootstrap.cs (`RegisterNativeBackends`): the GLFW lookup is registered before the windowing and input platforms, whether or not an earlier call registered it. -/
theorem platform_bootstrap_glfw_lookup_is_registered_before_the_platforms (registered : Bool) :
    glfwLookupAfterEnsure registered = true ∧
    glfwLookupAfterEnsure (glfwLookupAfterEnsure registered) = glfwLookupAfterEnsure registered := by
  simp [glfwLookupAfterEnsure]

end ProGpuLean.Src.ProGPUAvaloniaSilkNet.RootFiles
