import ProGpuLean.Catalogs.ShaderCatalogDataPart01
import ProGpuLean.Catalogs.ShaderCatalogDataPart02

namespace ProGpuLean.Catalogs.ShaderCatalog
open ProGpuLean.Catalogs.ShaderCatalogTypes
open ProGpuLean.Catalogs.ShaderCatalogDataPart01
open ProGpuLean.Catalogs.ShaderCatalogDataPart02

def allProGpuShaders : List ShaderCatalogEntry := shaderChunk0 ++ shaderChunk1 ++ shaderChunk2 ++ shaderChunk3 ++ shaderChunk4 ++ shaderChunk5 ++ shaderChunk6 ++ shaderChunk7 ++ shaderChunk8

def countFamily (f : ShaderFamily) (xs : List ShaderCatalogEntry) : Nat :=
  (xs.filter (fun s => s.family == f)).length

private theorem chunk0_props :
    shaderChunk0.length = 15 ∧
    (shaderChunk0.filter (fun s => !s.isInline)).length = 15 ∧
    (shaderChunk0.filter (fun s => s.isInline)).length = 0 ∧
    shaderChunk0.all ShaderCatalogEntry.satisfiesWgpuLimits = true ∧
    strictlySorted (shaderChunk0.map (·.path)) = true ∧
    countFamily .blendColor shaderChunk0 = 2 ∧
    countFamily .effectsFilters shaderChunk0 = 0 ∧
    countFamily .vectorPath shaderChunk0 = 1 ∧
    countFamily .textGlyph shaderChunk0 = 5 ∧
    countFamily .textureMediaCharts shaderChunk0 = 6 ∧
    countFamily .scene3dRtEffects shaderChunk0 = 1 := by decide

private theorem chunk1_props :
    shaderChunk1.length = 15 ∧
    (shaderChunk1.filter (fun s => !s.isInline)).length = 15 ∧
    (shaderChunk1.filter (fun s => s.isInline)).length = 0 ∧
    shaderChunk1.all ShaderCatalogEntry.satisfiesWgpuLimits = true ∧
    strictlySorted (shaderChunk1.map (·.path)) = true ∧
    countFamily .blendColor shaderChunk1 = 0 ∧
    countFamily .effectsFilters shaderChunk1 = 1 ∧
    countFamily .vectorPath shaderChunk1 = 8 ∧
    countFamily .textGlyph shaderChunk1 = 1 ∧
    countFamily .textureMediaCharts shaderChunk1 = 2 ∧
    countFamily .scene3dRtEffects shaderChunk1 = 3 := by decide

private theorem chunk2_props :
    shaderChunk2.length = 15 ∧
    (shaderChunk2.filter (fun s => !s.isInline)).length = 15 ∧
    (shaderChunk2.filter (fun s => s.isInline)).length = 0 ∧
    shaderChunk2.all ShaderCatalogEntry.satisfiesWgpuLimits = true ∧
    strictlySorted (shaderChunk2.map (·.path)) = true ∧
    countFamily .blendColor shaderChunk2 = 1 ∧
    countFamily .effectsFilters shaderChunk2 = 2 ∧
    countFamily .vectorPath shaderChunk2 = 3 ∧
    countFamily .textGlyph shaderChunk2 = 4 ∧
    countFamily .textureMediaCharts shaderChunk2 = 3 ∧
    countFamily .scene3dRtEffects shaderChunk2 = 2 := by decide

private theorem chunk3_props :
    shaderChunk3.length = 15 ∧
    (shaderChunk3.filter (fun s => !s.isInline)).length = 15 ∧
    (shaderChunk3.filter (fun s => s.isInline)).length = 0 ∧
    shaderChunk3.all ShaderCatalogEntry.satisfiesWgpuLimits = true ∧
    strictlySorted (shaderChunk3.map (·.path)) = true ∧
    countFamily .blendColor shaderChunk3 = 4 ∧
    countFamily .effectsFilters shaderChunk3 = 8 ∧
    countFamily .vectorPath shaderChunk3 = 1 ∧
    countFamily .textGlyph shaderChunk3 = 0 ∧
    countFamily .textureMediaCharts shaderChunk3 = 2 ∧
    countFamily .scene3dRtEffects shaderChunk3 = 0 := by decide

private theorem chunk4_props :
    shaderChunk4.length = 15 ∧
    (shaderChunk4.filter (fun s => !s.isInline)).length = 14 ∧
    (shaderChunk4.filter (fun s => s.isInline)).length = 1 ∧
    shaderChunk4.all ShaderCatalogEntry.satisfiesWgpuLimits = true ∧
    strictlySorted (shaderChunk4.map (·.path)) = true ∧
    countFamily .blendColor shaderChunk4 = 2 ∧
    countFamily .effectsFilters shaderChunk4 = 5 ∧
    countFamily .vectorPath shaderChunk4 = 1 ∧
    countFamily .textGlyph shaderChunk4 = 1 ∧
    countFamily .textureMediaCharts shaderChunk4 = 6 ∧
    countFamily .scene3dRtEffects shaderChunk4 = 0 := by decide

private theorem chunk5_props :
    shaderChunk5.length = 15 ∧
    (shaderChunk5.filter (fun s => !s.isInline)).length = 15 ∧
    (shaderChunk5.filter (fun s => s.isInline)).length = 0 ∧
    shaderChunk5.all ShaderCatalogEntry.satisfiesWgpuLimits = true ∧
    strictlySorted (shaderChunk5.map (·.path)) = true ∧
    countFamily .blendColor shaderChunk5 = 4 ∧
    countFamily .effectsFilters shaderChunk5 = 3 ∧
    countFamily .vectorPath shaderChunk5 = 2 ∧
    countFamily .textGlyph shaderChunk5 = 0 ∧
    countFamily .textureMediaCharts shaderChunk5 = 6 ∧
    countFamily .scene3dRtEffects shaderChunk5 = 0 := by decide

private theorem chunk6_props :
    shaderChunk6.length = 16 ∧
    (shaderChunk6.filter (fun s => !s.isInline)).length = 15 ∧
    (shaderChunk6.filter (fun s => s.isInline)).length = 1 ∧
    shaderChunk6.all ShaderCatalogEntry.satisfiesWgpuLimits = true ∧
    strictlySorted (shaderChunk6.map (·.path)) = true ∧
    countFamily .blendColor shaderChunk6 = 0 ∧
    countFamily .effectsFilters shaderChunk6 = 1 ∧
    countFamily .vectorPath shaderChunk6 = 8 ∧
    countFamily .textGlyph shaderChunk6 = 2 ∧
    countFamily .textureMediaCharts shaderChunk6 = 2 ∧
    countFamily .scene3dRtEffects shaderChunk6 = 3 := by decide

private theorem chunk7_props :
    shaderChunk7.length = 15 ∧
    (shaderChunk7.filter (fun s => !s.isInline)).length = 15 ∧
    (shaderChunk7.filter (fun s => s.isInline)).length = 0 ∧
    shaderChunk7.all ShaderCatalogEntry.satisfiesWgpuLimits = true ∧
    strictlySorted (shaderChunk7.map (·.path)) = true ∧
    countFamily .blendColor shaderChunk7 = 0 ∧
    countFamily .effectsFilters shaderChunk7 = 1 ∧
    countFamily .vectorPath shaderChunk7 = 2 ∧
    countFamily .textGlyph shaderChunk7 = 1 ∧
    countFamily .textureMediaCharts shaderChunk7 = 2 ∧
    countFamily .scene3dRtEffects shaderChunk7 = 9 := by decide

private theorem chunk8_props :
    shaderChunk8.length = 15 ∧
    (shaderChunk8.filter (fun s => !s.isInline)).length = 15 ∧
    (shaderChunk8.filter (fun s => s.isInline)).length = 0 ∧
    shaderChunk8.all ShaderCatalogEntry.satisfiesWgpuLimits = true ∧
    strictlySorted (shaderChunk8.map (·.path)) = true ∧
    countFamily .blendColor shaderChunk8 = 0 ∧
    countFamily .effectsFilters shaderChunk8 = 0 ∧
    countFamily .vectorPath shaderChunk8 = 1 ∧
    countFamily .textGlyph shaderChunk8 = 0 ∧
    countFamily .textureMediaCharts shaderChunk8 = 0 ∧
    countFamily .scene3dRtEffects shaderChunk8 = 14 := by decide

private theorem chunk0_1_bridge : strLt "src/ProGPU.Backend/Shaders/GroupBlend.wgsl" "src/ProGPU.Backend/Shaders/HintedGlyphPaint.wgsl" = true := by decide
private theorem chunk1_2_bridge : strLt "src/ProGPU.Backend/Shaders/RayTracingPipelineReorder.wgsl" "src/ProGPU.Backend/Shaders/RayTracingQuery.wgsl" = true := by decide
private theorem chunk2_3_bridge : strLt "src/ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl" "src/ProGPU.Backend/Shaders/TextureLayerCompositor.wgsl" = true := by decide
private theorem chunk3_4_bridge : strLt "src/ProGPU.Compute/Shaders/ImageLighting.wgsl" "src/ProGPU.Compute/Shaders/Magnifier.wgsl" = true := by decide
private theorem chunk4_5_bridge : strLt "src/ProGPU.DirectX/Shaders/LinePixel.wgsl" "src/ProGPU.DirectX/Shaders/LineVertex.wgsl" = true := by decide
private theorem chunk5_6_bridge : strLt "src/ProGPU.Native/Shaders/NativeLayerEffectMaterialNoise.wgsl" "src/ProGPU.Native/Shaders/NativeMonotoneArea.wgsl" = true := by decide
private theorem chunk6_7_bridge : strLt "src/ProGPU.Scene/Shaders/BackdropMaterial.wgsl" "src/ProGPU.Scene/Shaders/CustomGrid.wgsl" = true := by decide
private theorem chunk7_8_bridge : strLt "src/ProGPU.Scene/Shaders/WpfBytecodeAffineEffect.wgsl" "src/ProGPU.Scene/Shaders/WpfBytecodeEffect.wgsl" = true := by decide

private theorem count_family_append (f : ShaderFamily) (xs ys : List ShaderCatalogEntry) :
    countFamily f (xs ++ ys) = countFamily f xs + countFamily f ys := by
  simp [countFamily, List.filter_append, List.length_append]

/-- **100% ProGPU Shader Catalog Cardinality**: 134 shader files + 2 inline generators = 136 shaders. -/
theorem progpu_shader_catalog_count :
    allProGpuShaders.length = 136 ∧
    (allProGpuShaders.filter (fun s => !s.isInline)).length = 134 ∧
    (allProGpuShaders.filter (fun s => s.isInline)).length = 2 := by
  simp only [allProGpuShaders, List.filter_append, List.length_append,
    chunk0_props.1, chunk1_props.1, chunk2_props.1, chunk3_props.1, chunk4_props.1,
    chunk5_props.1, chunk6_props.1, chunk7_props.1, chunk8_props.1,
    chunk0_props.2.1, chunk1_props.2.1, chunk2_props.2.1, chunk3_props.2.1, chunk4_props.2.1,
    chunk5_props.2.1, chunk6_props.2.1, chunk7_props.2.1, chunk8_props.2.1,
    chunk0_props.2.2.1, chunk1_props.2.2.1, chunk2_props.2.2.1, chunk3_props.2.2.1, chunk4_props.2.2.1,
    chunk5_props.2.2.1, chunk6_props.2.2.1, chunk7_props.2.2.1, chunk8_props.2.2.1]
  decide

/-- **WebGPU Limit & Proof-Mapping Soundness**: All 136 shaders obey `group < 4`,
    `workgroupInvocations ≤ 256`, and map to a non-empty kernel-audited theorem. -/
theorem progpu_shader_catalog_wgpu_limits :
    allProGpuShaders.all ShaderCatalogEntry.satisfiesWgpuLimits = true := by
  simp only [allProGpuShaders, List.all_append,
    chunk0_props.2.2.2.1, chunk1_props.2.2.2.1, chunk2_props.2.2.2.1, chunk3_props.2.2.2.1,
    chunk4_props.2.2.2.1, chunk5_props.2.2.2.1, chunk6_props.2.2.2.1, chunk7_props.2.2.2.1,
    chunk8_props.2.2.2.1, Bool.and_self]

/-- **Complete 6-Family Partition**: Exact shader counts per proof family sum to 136. -/
theorem progpu_shader_catalog_family_partition :
    countFamily .blendColor allProGpuShaders = 13 ∧
    countFamily .effectsFilters allProGpuShaders = 21 ∧
    countFamily .vectorPath allProGpuShaders = 27 ∧
    countFamily .textGlyph allProGpuShaders = 14 ∧
    countFamily .textureMediaCharts allProGpuShaders = 29 ∧
    countFamily .scene3dRtEffects allProGpuShaders = 32 := by
  simp only [allProGpuShaders, count_family_append,
    chunk0_props.2.2.2.2.2.1, chunk1_props.2.2.2.2.2.1, chunk2_props.2.2.2.2.2.1,
    chunk3_props.2.2.2.2.2.1, chunk4_props.2.2.2.2.2.1, chunk5_props.2.2.2.2.2.1,
    chunk6_props.2.2.2.2.2.1, chunk7_props.2.2.2.2.2.1, chunk8_props.2.2.2.2.2.1,
    chunk0_props.2.2.2.2.2.2.1, chunk1_props.2.2.2.2.2.2.1, chunk2_props.2.2.2.2.2.2.1,
    chunk3_props.2.2.2.2.2.2.1, chunk4_props.2.2.2.2.2.2.1, chunk5_props.2.2.2.2.2.2.1,
    chunk6_props.2.2.2.2.2.2.1, chunk7_props.2.2.2.2.2.2.1, chunk8_props.2.2.2.2.2.2.1,
    chunk0_props.2.2.2.2.2.2.2.1, chunk1_props.2.2.2.2.2.2.2.1, chunk2_props.2.2.2.2.2.2.2.1,
    chunk3_props.2.2.2.2.2.2.2.1, chunk4_props.2.2.2.2.2.2.2.1, chunk5_props.2.2.2.2.2.2.2.1,
    chunk6_props.2.2.2.2.2.2.2.1, chunk7_props.2.2.2.2.2.2.2.1, chunk8_props.2.2.2.2.2.2.2.1,
    chunk0_props.2.2.2.2.2.2.2.2.1, chunk1_props.2.2.2.2.2.2.2.2.1, chunk2_props.2.2.2.2.2.2.2.2.1,
    chunk3_props.2.2.2.2.2.2.2.2.1, chunk4_props.2.2.2.2.2.2.2.2.1, chunk5_props.2.2.2.2.2.2.2.2.1,
    chunk6_props.2.2.2.2.2.2.2.2.1, chunk7_props.2.2.2.2.2.2.2.2.1, chunk8_props.2.2.2.2.2.2.2.2.1,
    chunk0_props.2.2.2.2.2.2.2.2.2.1, chunk1_props.2.2.2.2.2.2.2.2.2.1, chunk2_props.2.2.2.2.2.2.2.2.2.1,
    chunk3_props.2.2.2.2.2.2.2.2.2.1, chunk4_props.2.2.2.2.2.2.2.2.2.1, chunk5_props.2.2.2.2.2.2.2.2.2.1,
    chunk6_props.2.2.2.2.2.2.2.2.2.1, chunk7_props.2.2.2.2.2.2.2.2.2.1, chunk8_props.2.2.2.2.2.2.2.2.2.1,
    chunk0_props.2.2.2.2.2.2.2.2.2.2, chunk1_props.2.2.2.2.2.2.2.2.2.2, chunk2_props.2.2.2.2.2.2.2.2.2.2,
    chunk3_props.2.2.2.2.2.2.2.2.2.2, chunk4_props.2.2.2.2.2.2.2.2.2.2, chunk5_props.2.2.2.2.2.2.2.2.2.2,
    chunk6_props.2.2.2.2.2.2.2.2.2.2, chunk7_props.2.2.2.2.2.2.2.2.2.2, chunk8_props.2.2.2.2.2.2.2.2.2.2]
  decide

private theorem chunk0_head : (shaderChunk0.map (·.path)).head? = some "eng/fixtures/drawing-extension-package-consumer/Shaders/Consumer.wgsl" := rfl
private theorem chunk0_last : (shaderChunk0.map (·.path)).getLast? = some "src/ProGPU.Backend/Shaders/GroupBlend.wgsl" := rfl
private theorem chunk1_head : (shaderChunk1.map (·.path)).head? = some "src/ProGPU.Backend/Shaders/HintedGlyphPaint.wgsl" := rfl
private theorem chunk1_last : (shaderChunk1.map (·.path)).getLast? = some "src/ProGPU.Backend/Shaders/RayTracingPipelineReorder.wgsl" := rfl
private theorem chunk2_head : (shaderChunk2.map (·.path)).head? = some "src/ProGPU.Backend/Shaders/RayTracingQuery.wgsl" := rfl
private theorem chunk2_last : (shaderChunk2.map (·.path)).getLast? = some "src/ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl" := rfl
private theorem chunk3_head : (shaderChunk3.map (·.path)).head? = some "src/ProGPU.Backend/Shaders/TextureLayerCompositor.wgsl" := rfl
private theorem chunk3_last : (shaderChunk3.map (·.path)).getLast? = some "src/ProGPU.Compute/Shaders/ImageLighting.wgsl" := rfl
private theorem chunk4_head : (shaderChunk4.map (·.path)).head? = some "src/ProGPU.Compute/Shaders/Magnifier.wgsl" := rfl
private theorem chunk4_last : (shaderChunk4.map (·.path)).getLast? = some "src/ProGPU.DirectX/Shaders/LinePixel.wgsl" := rfl
private theorem chunk5_head : (shaderChunk5.map (·.path)).head? = some "src/ProGPU.DirectX/Shaders/LineVertex.wgsl" := rfl
private theorem chunk5_last : (shaderChunk5.map (·.path)).getLast? = some "src/ProGPU.Native/Shaders/NativeLayerEffectMaterialNoise.wgsl" := rfl
private theorem chunk6_head : (shaderChunk6.map (·.path)).head? = some "src/ProGPU.Native/Shaders/NativeMonotoneArea.wgsl" := rfl
private theorem chunk6_last : (shaderChunk6.map (·.path)).getLast? = some "src/ProGPU.Scene/Shaders/BackdropMaterial.wgsl" := rfl
private theorem chunk7_head : (shaderChunk7.map (·.path)).head? = some "src/ProGPU.Scene/Shaders/CustomGrid.wgsl" := rfl
private theorem chunk7_last : (shaderChunk7.map (·.path)).getLast? = some "src/ProGPU.Scene/Shaders/WpfBytecodeAffineEffect.wgsl" := rfl
private theorem chunk8_head : (shaderChunk8.map (·.path)).head? = some "src/ProGPU.Scene/Shaders/WpfBytecodeEffect.wgsl" := rfl
private theorem chunk8_last : (shaderChunk8.map (·.path)).getLast? = some "src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl" := rfl

private theorem get_last_opt_append_of_some {α : Type} (xs ys : List α) (b : α) (h : ys.getLast? = some b) :
    (xs ++ ys).getLast? = some b := by
  induction xs with
  | nil => exact h
  | cons x xt ih =>
    cases xt with
    | nil =>
      cases ys with
      | nil => simp at h
      | cons y yt => simpa [List.getLast?_cons_cons] using h
    | cons x2 xt2 =>
      simpa [List.cons_append, List.getLast?_cons_cons] using ih

private theorem head_opt_append_of_some {α : Type} (xs ys : List α) (a : α) (h : xs.head? = some a) :
    (xs ++ ys).head? = some a := by
  cases xs with
  | nil => simp at h
  | cons x xt => simpa using h

private theorem progpu_shader_catalog_strictly_sorted :
    strictlySorted (allProGpuShaders.map (·.path)) = true := by
  simp only [allProGpuShaders, List.map_append]
  have s01 : strictlySorted (shaderChunk0.map (·.path) ++ shaderChunk1.map (·.path)) = true :=
    strictly_sorted_append _ _ chunk0_props.2.2.2.2.1 chunk1_props.2.2.2.2.1
      (fun a b ha hb => by rw [chunk0_last] at ha; rw [chunk1_head] at hb; injection ha with h1; injection hb with h2; subst h1; subst h2; exact chunk0_1_bridge)
  have l01 : (shaderChunk0.map (·.path) ++ shaderChunk1.map (·.path)).getLast? = some "src/ProGPU.Backend/Shaders/RayTracingPipelineReorder.wgsl" := get_last_opt_append_of_some _ _ _ chunk1_last
  have s02 : strictlySorted ((shaderChunk0.map (·.path) ++ shaderChunk1.map (·.path)) ++ shaderChunk2.map (·.path)) = true :=
    strictly_sorted_append _ _ s01 chunk2_props.2.2.2.2.1
      (fun a b ha hb => by rw [l01] at ha; rw [chunk2_head] at hb; injection ha with h1; injection hb with h2; subst h1; subst h2; exact chunk1_2_bridge)
  have l02 : ((shaderChunk0.map (·.path) ++ shaderChunk1.map (·.path)) ++ shaderChunk2.map (·.path)).getLast? = some "src/ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl" := get_last_opt_append_of_some _ _ _ chunk2_last
  have s03 := strictly_sorted_append _ _ s02 chunk3_props.2.2.2.2.1
      (fun a b ha hb => by rw [l02] at ha; rw [chunk3_head] at hb; injection ha with h1; injection hb with h2; subst h1; subst h2; exact chunk2_3_bridge)
  have l03 : (((shaderChunk0.map (·.path) ++ shaderChunk1.map (·.path)) ++ shaderChunk2.map (·.path)) ++ shaderChunk3.map (·.path)).getLast? = some "src/ProGPU.Compute/Shaders/ImageLighting.wgsl" := get_last_opt_append_of_some _ _ _ chunk3_last
  have s04 := strictly_sorted_append _ _ s03 chunk4_props.2.2.2.2.1
      (fun a b ha hb => by rw [l03] at ha; rw [chunk4_head] at hb; injection ha with h1; injection hb with h2; subst h1; subst h2; exact chunk3_4_bridge)
  have l04 : ((((shaderChunk0.map (·.path) ++ shaderChunk1.map (·.path)) ++ shaderChunk2.map (·.path)) ++ shaderChunk3.map (·.path)) ++ shaderChunk4.map (·.path)).getLast? = some "src/ProGPU.DirectX/Shaders/LinePixel.wgsl" := get_last_opt_append_of_some _ _ _ chunk4_last
  have s05 := strictly_sorted_append _ _ s04 chunk5_props.2.2.2.2.1
      (fun a b ha hb => by rw [l04] at ha; rw [chunk5_head] at hb; injection ha with h1; injection hb with h2; subst h1; subst h2; exact chunk4_5_bridge)
  have l05 : (((((shaderChunk0.map (·.path) ++ shaderChunk1.map (·.path)) ++ shaderChunk2.map (·.path)) ++ shaderChunk3.map (·.path)) ++ shaderChunk4.map (·.path)) ++ shaderChunk5.map (·.path)).getLast? = some "src/ProGPU.Native/Shaders/NativeLayerEffectMaterialNoise.wgsl" := get_last_opt_append_of_some _ _ _ chunk5_last
  have s06 := strictly_sorted_append _ _ s05 chunk6_props.2.2.2.2.1
      (fun a b ha hb => by rw [l05] at ha; rw [chunk6_head] at hb; injection ha with h1; injection hb with h2; subst h1; subst h2; exact chunk5_6_bridge)
  have l06 : ((((((shaderChunk0.map (·.path) ++ shaderChunk1.map (·.path)) ++ shaderChunk2.map (·.path)) ++ shaderChunk3.map (·.path)) ++ shaderChunk4.map (·.path)) ++ shaderChunk5.map (·.path)) ++ shaderChunk6.map (·.path)).getLast? = some "src/ProGPU.Scene/Shaders/BackdropMaterial.wgsl" := get_last_opt_append_of_some _ _ _ chunk6_last
  have s07 := strictly_sorted_append _ _ s06 chunk7_props.2.2.2.2.1
      (fun a b ha hb => by rw [l06] at ha; rw [chunk7_head] at hb; injection ha with h1; injection hb with h2; subst h1; subst h2; exact chunk6_7_bridge)
  have l07 : (((((((shaderChunk0.map (·.path) ++ shaderChunk1.map (·.path)) ++ shaderChunk2.map (·.path)) ++ shaderChunk3.map (·.path)) ++ shaderChunk4.map (·.path)) ++ shaderChunk5.map (·.path)) ++ shaderChunk6.map (·.path)) ++ shaderChunk7.map (·.path)).getLast? = some "src/ProGPU.Scene/Shaders/WpfBytecodeAffineEffect.wgsl" := get_last_opt_append_of_some _ _ _ chunk7_last
  exact strictly_sorted_append _ _ s07 chunk8_props.2.2.2.2.1
      (fun a b ha hb => by rw [l07] at ha; rw [chunk8_head] at hb; injection ha with h1; injection hb with h2; subst h1; subst h2; exact chunk7_8_bridge)

/-- **Unique Paths Theorem (Pairwise Distinct)**: All 136 ProGPU shaders have strictly distinct paths! -/
theorem progpu_shader_catalog_unique_paths :
    (allProGpuShaders.map (·.path)).Pairwise (· ≠ ·) :=
  strictly_sorted_nodup _ progpu_shader_catalog_strictly_sorted

end ProGpuLean.Catalogs.ShaderCatalog
