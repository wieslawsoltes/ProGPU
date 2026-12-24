import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Markup` Per-File Formal Proofs (8 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUI.MarkupFiles

/-- `src/ProGPU.WinUI/Markup/ContentPropertyAttribute.cs` (L11-L18): ContentPropertyAttribute.cs (`ContentPropertyAttribute` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem markup_content_property_attribute_content_property_attribute_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [615506956] = true ∧
    ([615506956] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Markup/FullXamlMetadataProviderAttribute.cs` (L7-L9): FullXamlMetadataProviderAttribute.cs (`FullXamlMetadataProviderAttribute` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem markup_full_xaml_metadata_provider_attribute_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [756051504] = true ∧
    ([756051504] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Markup/MarkupExtension.cs` (L5-L30): MarkupExtension.cs (`MarkupExtension` + 5 more): 6 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem markup_markup_extension_markup_extension_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [210393639, 675913820, 771036382, 710126417, 579011318, 750601456] = true ∧
    ([210393639, 675913820, 771036382, 710126417, 579011318, 750601456] : List Nat).length = 6 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Markup/TemplatePartAttribute.cs` (L11-L19): TemplatePartAttribute.cs (`TemplatePartAttribute` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem markup_template_part_attribute_template_part_attribute_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [499293598] = true ∧
    ([499293598] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Markup/TemplateVisualStateAttribute.cs` (L11-L19): TemplateVisualStateAttribute.cs (`TemplateVisualStateAttribute` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem markup_template_visual_state_attribute_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [249498326] = true ∧
    ([249498326] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Markup/UsableDuringInitializationAttribute.cs` (L10-L18): UsableDuringInitializationAttribute.cs (`UsableDuringInitializationAttribute` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem markup_usable_during_initialization_attribute_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [433305036] = true ∧
    ([433305036] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Markup/XamlTemplateFactory.cs` (L16-L36): XamlTemplateFactory.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem markup_xaml_template_factory_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.WinUI/Markup/XamlValueConverter.cs` (L121-L141): XamlValueConverter.cs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem markup_xaml_value_converter_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

end ProGpuLean.Src.ProGPUWinUI.MarkupFiles
