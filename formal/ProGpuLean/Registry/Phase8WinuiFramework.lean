import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsPhase8WinuiFramework : List LawEntry := [
  { theoremName := "ProGpuLean.WinUI.Documents.rich_block_rebase_preserves_rel_offset_and_collapses"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Documents/RichBlockLayoutCache.cs"
    sourceLines := "L84-L97"
    summary     := "RichBlockLayoutCache::RebaseTextPositions preserves relative character offsets and collapses sequential rebases into the final offset." },
  { theoremName := "ProGpuLean.WinUI.Media.geometry_group_bounds_union_nonneg_and_encloses"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Media/GeometryGroup.cs"
    sourceLines := "L76-L108"
    summary     := "GeometryGroup bounding-box fold produces non-negative width/height and encloses both child rects." },
  { theoremName := "ProGpuLean.WinUI.Automation.automation_runtime_id_u64_split_bijection"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Automation/Peers/AutomationPeer.cs"
    sourceLines := "L44-L52"
    summary     := "AutomationPeer 64-bit runtime ID high/low 32-bit split is an exact bijection on [0, 2^64)." },
  { theoremName := "ProGpuLean.WinUI.Input.gesture_inertia_decelerate_never_overshoots_zero"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Input/GestureRecognizer.cs"
    sourceLines := "L891-L892"
    summary     := "GestureRecognizer scalar inertia deceleration never crosses zero, preserves sign, and fixes 0." },
  { theoremName := "ProGpuLean.WinUI.Composition.inset_clip_bounds_nonneg_and_inside_visual"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Composition/CompositionClips.cs"
    sourceLines := "L287-L300"
    summary     := "InsetClip bounds width/height are always >= 0 and lie strictly inside [0,w]x[0,h] for non-negative insets." },
  { theoremName := "ProGpuLean.WinUI.Windows.display_resolution_scale_bucket_table_valid"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Windows/Graphics/Display/DisplayInformation.cs"
    sourceLines := "L135-L171"
    summary     := "DisplayInformation 16-bucket ResolutionScale table is strictly ascending in [100,500] and snaps every bucket to itself." },
  { theoremName := "ProGpuLean.WinUI.Markup.conditional_xaml_negation_duality_and_empty_eval"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Markup/ConditionalXaml.cs"
    sourceLines := "L34-L77"
    summary     := "ConditionalXaml Is*NotPresent predicates are exact boolean negations of positive predicates, with empty evaluator returning false/true." },
  { theoremName := "ProGpuLean.WinUI.Platform.nonclient_registration_miss_preserves_defaults"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Platform/InputNonClientPointerSourceRegistration.cs"
    sourceLines := "L94-L156"
    summary     := "Missing window registration in InputNonClientPointerSourceRegistration short-circuits false while preserving allowRectChange=true and windowId." },
  { theoremName := "ProGpuLean.WinUI.Shapes.shape_stretch_uniform_le_uniform_to_fill"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Shapes/Shape.cs"
    sourceLines := "L157-L180"
    summary     := "Shape stroke-adjusted target extents are non-negative and Stretch.Uniform (min) <= Stretch.UniformToFill (max)." },
  { theoremName := "ProGpuLean.WinUI.Content.content_transform_bounds_encloses_all_4_corners"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Content/ContentCoordinateConverter.cs"
    sourceLines := "L273-L324"
    summary     := "ContentCoordinateConverter::TransformBounds yields non-negative extents enclosing all 4 transformed corners." },
  { theoremName := "ProGpuLean.WinUI.Data.binding_path_segment_kind_separation_and_equiv"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Data/BindingExpression.cs"
    sourceLines := "L19-L60"
    summary     := "BindingPathSegment separates Member, IntegerIndexer, and StringIndexer constructors injectively." },
  { theoremName := "ProGpuLean.WinUI.HotReload.hot_reload_type_chain_confluent_to_latest"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/HotReload/HotReloadTypeMappings.cs"
    sourceLines := "L16-L76"
    summary     := "Transitive root canonicalization in HotReloadTypeMappings makes GetLatestType confluent across root, mid, and latest types." },
  { theoremName := "ProGpuLean.WinUI.Windowing.display_area_saturating_square_sum_exact_and_comm"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Windowing/DisplayArea.cs"
    sourceLines := "L167-L190"
    summary     := "DisplayArea::SaturatingSquareSum equals min(a^2+b^2, 2^64-1) without 64-bit overflow and is commutative." },
  { theoremName := "ProGpuLean.WinUI.Hosting.element_composition_preview_affinity_and_idempotence"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Hosting/ElementCompositionPreview.cs"
    sourceLines := "L43-L74"
    summary     := "SetElementChildVisual enforces compositor affinity, is idempotent on same child, and clears child cleanly on none." },
  { theoremName := "ProGpuLean.WinUI.Navigation.navigation_modes_dense_distinct_discriminants"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Navigation/Navigation.cs"
    sourceLines := "L6-L82"
    summary     := "NavigationMode (0..3) and NavigationCacheMode (0..2) have dense pairwise-distinct discriminants." },
  { theoremName := "ProGpuLean.WinUI.Properties.winui_assembly_internals_visible_to_3_friends"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/Properties/AssemblyInfo.cs"
    sourceLines := "L4-L25"
    summary     := "ProGPU.WinUI InternalsVisibleTo whitelist grants access exclusively to 3 pairwise-distinct strong-named friend assemblies." },
  { theoremName := "ProGpuLean.WinUI.System.theme_settings_guard_and_notify_idempotent"
    subsystem   := "WinUI"
    sourceFile  := "src/ProGPU.WinUI/System/ThemeSettings.cs"
    sourceLines := "L36-L118"
    summary     := "ThemeSettings rejects windowId=0, clears scheme when highContrast=false, and raises Changed iff state strictly differs." },
  { theoremName := "ProGpuLean.WinUICharts.Renderers.candlestick_body_height_ge_1_and_ordered"
    subsystem   := "Charts"
    sourceFile  := "src/ProGPU.WinUI.Charts/Renderers/CandlestickRenderer.cs"
    sourceLines := "L40-L63"
    summary     := "CandlestickRenderer body geometry ensures top <= bottom and height = max(1, bottom - top) >= 1 even when Open == Close." },
  { theoremName := "ProGpuLean.WinUICharts.Components.tooltip_card_height_mono_and_vertical_clamp_safe"
    subsystem   := "Charts"
    sourceFile  := "src/ProGPU.WinUI.Charts/Components/TooltipComponent.cs"
    sourceLines := "L123-L137"
    summary     := "TooltipComponent cardHeight = 35 + 18*n >= 53 for n >= 1 and vertical clamp keeps tooltip bottom <= plotBottom." },
  { theoremName := "ProGpuLean.WinRT.Properties.winrt_assembly_internals_visible_to_winui_only"
    subsystem   := "WinRT"
    sourceFile  := "src/ProGPU.WinRT/Properties/AssemblyInfo.cs"
    sourceLines := "L3-L9"
    summary     := "ProGPU.WinRT grants InternalsVisibleTo exclusively to ProGPU.WinUI with strong-name public key." },
  { theoremName := "ProGpuLean.WinRT.Projection.winrt_projection_marker_vocabulary_distinct"
    subsystem   := "WinRT"
    sourceFile  := "src/ProGPU.WinRT/WinRT/ProjectionPrimitives.cs"
    sourceLines := "L1-L15"
    summary     := "WinRT projection primitives declare 2 pairwise-distinct marker types (IObjectReference and DerivedComposed)." }
]

end ProGpuLean.Registry
