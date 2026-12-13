import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsWinuiFramework : List LawEntry := [
  { theoremName := "ProGpuLean.Text.tom_safe_shift_in_bounds"
    subsystem   := "Text/WinUI"
    sourceFile  := "src/ProGPU.WinUI/Text/RichEditTextRange.cs"
    sourceLines := "L260-L405"
    summary     := "Overflow-free TOM position shifting clamps MinUnitCount/MaxUnitCount safely to [0, storyLen]." },
  { theoremName := "ProGpuLean.Text.tom_range_normalize_valid"
    subsystem   := "Text/WinUI"
    sourceFile  := "src/ProGPU.WinUI/Text/RichEditTextRange.cs"
    sourceLines := "L50-L120"
    summary     := "TOM range normalization guarantees 0 <= startPos <= endPos <= storyLen." },
  { theoremName := "ProGpuLean.Text.tom_track_preserves_caret_and_bounds"
    subsystem   := "Text/WinUI"
    sourceFile  := "src/ProGPU.WinUI/Text/RichEditTextRange.cs"
    sourceLines := "L188-L240"
    summary     := "TOM edit boundary tracking honors RangeGravity and preserves [0, newStoryLen] bounds without expanding carets." },
  { theoremName := "ProGpuLean.WinUI.winui_dp_animation_dominates"
    subsystem   := "WinUI/Core"
    sourceFile  := "src/ProGPU.WinUI/Core/DependencyObject.cs"
    sourceLines := "L950-L998"
    summary     := "WinUI 5-tier DependencyObject precedence guarantees Animation(4) dominates all lower value layers." },
  { theoremName := "ProGpuLean.WinUI.winui_dp_set_clear_local_roundtrip"
    subsystem   := "WinUI/Core"
    sourceFile  := "src/ProGPU.WinUI/Core/DependencyObject.cs"
    sourceLines := "L950-L998"
    summary     := "Setting and clearing a previously unset local value restores the exact prior effective value." },
  { theoremName := "ProGpuLean.WinUI.winui_dp_non_inheritable_ignores_parent"
    subsystem   := "WinUI/Core"
    sourceFile  := "src/ProGPU.WinUI/Core/DependencyObject.cs"
    sourceLines := "L980-L992"
    summary     := "Non-inheritable DependencyProperties never leak parent values when cleared." },
  { theoremName := "ProGpuLean.WinUI.winui_vsm_failed_apply_restores_prev"
    subsystem   := "WinUI/VisualState"
    sourceFile  := "src/ProGPU.WinUI/Core/VisualStateManager.cs"
    sourceLines := "L1-L90"
    summary     := "Failed VisualStateManager ApplyState rolls back atomically to the exact previous state." },
  { theoremName := "ProGpuLean.WinUI.winui_dispatcher_high_dominates"
    subsystem   := "WinUI/Dispatching"
    sourceFile  := "src/ProGPU.WinUI/Dispatching/DispatcherQueue.cs"
    sourceLines := "L1-L120"
    summary     := "DispatcherQueue High priority strictly dominates Normal and Low in FIFO order." },
  { theoremName := "ProGpuLean.WinUI.winui_shutdown_tracker_completes_at_zero"
    subsystem   := "WinUI/Dispatching"
    sourceFile  := "src/ProGPU.WinUI/Dispatching/DispatcherQueue.cs"
    sourceLines := "L120-L220"
    summary     := "ShutdownDeferralTracker marks shutdown complete as soon as active deferrals drop to 0 after sealing." },
  { theoremName := "ProGpuLean.WinUI.winui_shutdown_tracker_rejects_after_seal"
    subsystem   := "WinUI/Dispatching"
    sourceFile  := "src/ProGPU.WinUI/Dispatching/DispatcherQueue.cs"
    sourceLines := "L120-L220"
    summary     := "Sealed ShutdownDeferralTracker rejects all subsequent deferral acquisitions." },
  { theoremName := "ProGpuLean.WinUI.winui_frame_back_forward_roundtrip"
    subsystem   := "WinUI/Navigation"
    sourceFile  := "src/ProGPU.WinUI/Controls/Frame.cs"
    sourceLines := "L80-L175"
    summary     := "Frame GoBack followed by GoForward is an exact bijection on (back, current, forward) stacks." },
  { theoremName := "ProGpuLean.WinUI.winui_frame_navigate_clears_forward"
    subsystem   := "WinUI/Navigation"
    sourceFile  := "src/ProGPU.WinUI/Controls/Frame.cs"
    sourceLines := "L80-L175"
    summary     := "Frame Navigate(page) always clears the forward navigation stack." },
  { theoremName := "ProGpuLean.WinUI.winui_range_base_clamp_bounds"
    subsystem   := "WinUI/Controls"
    sourceFile  := "src/ProGPU.WinUI/Controls/Primitives/RangeBase.cs"
    sourceLines := "L1-L90"
    summary     := "RangeBase clamping guarantees Minimum <= Value <= Maximum whenever Minimum <= Maximum." },
  { theoremName := "ProGpuLean.WinUI.charts_linear_scale_endpoints"
    subsystem   := "WinUI/Charts"
    sourceFile  := "src/ProGPU.WinUI.Charts/ChartScales.cs"
    sourceLines := "L55-L95"
    summary     := "LinearScale maps DomainMin -> RangeMin and DomainMax -> RangeMax exactly for non-degenerate domains." },
  { theoremName := "ProGpuLean.WinUI.charts_safe_zoom_range_invariant"
    subsystem   := "WinUI/Charts"
    sourceFile  := "src/ProGPU.WinUI.Charts/ChartControl.cs"
    sourceLines := "L225-L238"
    summary     := "Safe ChartControl SetZoomRange preserves 0 <= start, start + 2% <= end <= 100% without ArgumentException." },
  { theoremName := "ProGpuLean.WinUI.charts_dpi_snapper_idempotent"
    subsystem   := "WinUI/Charts"
    sourceFile  := "src/ProGPU.WinUI.Charts/ChartScales.cs"
    sourceLines := "L110-L135"
    summary     := "DpiSnapper quarter-pixel grid snapping is idempotent on snapped coordinates." },
  { theoremName := "ProGpuLean.WinUI.virtualization_hipow2_examples"
    subsystem   := "WinUI/Virtualization"
    sourceFile  := "src/ProGPU.Virtualization/VariableSizeIndex.cs"
    sourceLines := "L180-L190"
    summary     := "Fenwick tree HighestPowerOfTwoAtMost matches exact power-of-two bounds." },
  { theoremName := "ProGpuLean.WinUI.virtualization_viewport_range_valid"
    subsystem   := "WinUI/Virtualization"
    sourceFile  := "src/ProGPU.Virtualization/VirtualizingScrollPanel.cs"
    sourceLines := "L85-L105"
    summary     := "VirtualizingScrollPanel clamps realized [start, end] cleanly inside [0, itemsCount - 1]." },
  { theoremName := "ProGpuLean.WinUI.layout_grid_zero_star_safe"
    subsystem   := "WinUI/Layout"
    sourceFile  := "src/ProGPU.Layout/LayoutContainers.cs"
    sourceLines := "L200-L270"
    summary     := "GridPanel zero-star weight guard yields 0 instead of 0/0 NaN and bounds positive shares <= remaining." },
  { theoremName := "ProGpuLean.DirectManaged.uno_staging_pitch_aligned_and_covers"
    subsystem   := "Platform/Uno"
    sourceFile  := "src/ProGPU.Uno/ProGpuHostControl.cs"
    sourceLines := "L181-L188"
    summary     := "ProGpuHostControl staging row pitch is 256-byte aligned and encloses width*4*height." },
  { theoremName := "ProGpuLean.DirectManaged.winrt_software_bitmap_valid_and_monotone_dispose"
    subsystem   := "WinUI/WinRT"
    sourceFile  := "src/ProGPU.WinRT/Windows/Graphics/Imaging/SoftwareBitmap.cs"
    sourceLines := "L40-L106"
    summary     := "SoftwareBitmap enforces known pixel format, positive dimensions, and monotonic disposal." },
  { theoremName := "ProGpuLean.DirectManaged.winui_fluent_theme_init_always_reaches_ready"
    subsystem   := "WinUI/Themes"
    sourceFile  := "src/ProGPU.WinUI.Themes.Fluent/FluentThemeResources.cs"
    sourceLines := "L15-L34"
    summary     := "FluentThemeResources ensures module initializer executes before resource dictionary lookup." }
]

end ProGpuLean.Registry
