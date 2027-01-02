import ProGpuLean

/-!
  # ProGpuLean Executable Lean Oracle (`Oracle.lean`)

  Runs formally verified ProGPU core functions via `lake env lean --run Oracle.lean`
  over a line-delimited stdin/stdout protocol so Rust differential tests
  (`PROGPU_REQUIRE_LEAN_ORACLE=1 cargo test --locked --features gpu --lib lean_formal_tests`)
  can cross-validate production Rust & WGSL contracts directly against the
  kernel-proven Lean 4 specifications.
-/

open ProGpuLean.Catalogs.CodebaseCatalog
open ProGpuLean.Catalogs.ShaderCatalog
open ProGpuLean.Catalogs.ShaderCatalogTypes
open ProGpuLean.Catalogs.TextStackCatalog
open ProGpuLean.Core.Models.AbiLayout
open ProGpuLean.Core.Models.AtlasPacking
open ProGpuLean.Core.Models.BlendAndColor
open ProGpuLean.Core.Models.EffectsAndFilters
open ProGpuLean.Core.Models.FileInvariants
open ProGpuLean.Core.Models.FontsHintingColorAndSubsetting
open ProGpuLean.Core.Models.GeometryPathAndRayTracing
open ProGpuLean.Core.Models.Ieee754GpuMath
open ProGpuLean.Core.Models.ManagedAndPlatformUnits
open ProGpuLean.Core.Models.NativeAndRustUnits
open ProGpuLean.Core.Models.PlacementAndCoverage
open ProGpuLean.Core.Models.RasterAndBatching
open ProGpuLean.Core.Models.SceneGraphAndCompositor
open ProGpuLean.Core.Models.ShapingAndScripts
open ProGpuLean.Core.Models.TextAndGlyphShaders
open ProGpuLean.Core.Models.TextModel
open ProGpuLean.Core.Models.TextureMediaAndCharts
open ProGpuLean.Core.Models.WinUIFrameworkAndCharts
open ProGpuLean.Src.ProGPUBackend.ShadersPart01
open ProGpuLean.Src.ProGPUBackend.ShadersPart03
open ProGpuLean.Src.ProGPUCompute.ShadersPart01
open ProGpuLean.Src.ProGPUCompute.ShadersPart02
open ProGpuLean.Src.ProGPUDirectX.Root
open ProGpuLean.Src.ProGPUNative.Shaders.RootPart01
open ProGpuLean.Src.ProGPUNative.Text.Root
open ProGpuLean.Src.ProGPUNative.Text.Shaping
open ProGpuLean.Src.ProGPURust.Font.NativeSubset
open ProGpuLean.Src.ProGPURust.Font.Root
open ProGpuLean.Src.ProGPURust.NativeScene.EnginePart01
open ProGpuLean.Src.ProGPURust.NativeScene.EnginePart02
open ProGpuLean.Src.ProGPURust.NativeScene.EnginePart03
open ProGpuLean.Src.ProGPURust.Text.Glyph
open ProGpuLean.Src.ProGPURust.Text.NativeLayout
open ProGpuLean.Src.ProGPURust.Text.NativePipeline
open ProGpuLean.Src.ProGPURust.Text.Paint
open ProGpuLean.Src.ProGPURust.Text.Root
open ProGpuLean.Src.ProGPURust.Text.UnicodePart01
open ProGpuLean.Src.ProGPURust.Text.UnicodePart02
open ProGpuLean.Src.ProGPUWinUI.Text

private def parseMode (s : String) : TextRenderingMode :=
  match s.toNat?.getD 0 with
  | 0 => .aliased
  | 1 => .grayscale
  | _ => .clearType

private def showMode : TextRenderingMode → String
  | .aliased   => "0"
  | .grayscale => "1"
  | .clearType => "2"

private def structSizeByName (name : String) : Option Nat :=
  match name with
  | "GpuUniforms"             => some (layoutStruct gpuUniformsSpec).size
  | "GpuMaskSamplingUniforms" => some (layoutStruct gpuMaskSamplingSpec).size
  | "GpuMaskChainUniforms"    => some (layoutStruct gpuMaskChainSpec).size
  | "VectorVertex"            => some (layoutStruct vectorVertexSpec).size
  | "Brush"                   => some (layoutStruct brushSpec).size
  | "GradientStop"            => some (layoutStruct gradientStopSpec).size
  | "GpuSolidBoxInstance"     => some (layoutStruct gpuSolidBoxSpec).size
  | "GpuStrokeInstance"       => some (layoutStruct gpuStrokeSpec).size
  | "GpuMonotoneAreaInstance" => some (layoutStruct gpuMonotoneAreaSpec).size
  | "GpuGlyphInstance"        => some (layoutStruct gpuGlyphInstanceSpec).size
  | "GpuUprightGlyphInstance" => some (layoutStruct gpuUprightGlyphSpec).size
  | "GpuTextStyle"            => some (layoutStruct gpuTextStyleSpec).size
  | "GpuPathRecord"           => some (layoutStruct gpuPathRecordSpec).size
  | "GpuPathUniforms"         => some (layoutStruct gpuPathUniformsSpec).size
  | "GpuSegment"              => some (layoutStruct gpuSegmentSpec).size
  | "GpuScatterRaster"        => some (layoutStruct gpuScatterRasterSpec).size
  | "GpuGroupBlendUniforms"   => some (layoutStruct gpuGroupBlendSpec).size
  | "GpuAdvancedBlendUniforms" => some (layoutStruct gpuAdvancedBlendSpec).size
  | "GpuGaussianBlurParams"   => some (layoutStruct gpuGaussianBlurSpec).size
  | "GpuDropShadowParams"     => some (layoutStruct gpuDropShadowSpec).size
  | "BlurEffects"             => some (layoutStruct blurEffectsSpec).size
  | "WpfEffectUniforms"       => some (layoutStruct wpfEffectUniformsSpec).size
  | "HitTestQuery"            => some (layoutStruct hitTestQuerySpec).size
  | "HitTestPrimitive"        => some (layoutStruct hitTestPrimitiveSpec).size
  | "HitTestResult"           => some (layoutStruct hitTestResultSpec).size
  | "FrameCaptureOptions"     => some ProGpuLean.Api.NativeCoreCApi.frameCaptureOptionsSize
  | "FrameCaptureSummary"     => some ProGpuLean.Api.NativeCoreCApi.frameCaptureSummarySize
  | _                         => none

private def handleLine (line : String) : String :=
  let parts := (line.trimAscii.toString.splitOn " ").filter (fun s => !s.isEmpty)
  match parts with
  | ["ping"] => "pong"
  | ["struct_size", name] =>
    match structSizeByName name with
    | some sz => toString sz
    | none    => s!"ERR unknown_struct:{name}"
  | ["dynamic_stride", sz, align] =>
    toString (dynamicStride (sz.toNat?.getD 0) (align.toNat?.getD 256))
  | ["pack_solid_box", base, cnt, al, mvp, ell] =>
    let w := packSolidBoxClipFlags (base.toNat?.getD 0) (cnt.toNat?.getD 0) (al == "1") (mvp == "1") (ell == "1")
    s!"{w} {unpackSolidBoxBase w} {unpackSolidBoxCount w} {if unpackSolidBoxAliased w then 1 else 0} {if unpackSolidBoxUseMvp w then 1 else 0} {if unpackSolidBoxIsEllipse w then 1 else 0}"
  | ["pack_stroke", sc, ec, al, mvp] =>
    let w := packStrokeCapsFlags (sc.toNat?.getD 0) (ec.toNat?.getD 0) (al == "1") (mvp == "1")
    s!"{w} {unpackStrokeStartCap w} {unpackStrokeEndCap w} {if unpackStrokeAliased w then 1 else 0} {if unpackStrokeUseMvp w then 1 else 0}"
  | ["pack_upright_style", idx, tr] =>
    let w := packUprightStyle (idx.toNat?.getD 0) (tr.toNat?.getD 0)
    s!"{w} {unpackUprightStyleIdx w} {unpackUprightTransfer w}"
  | ["pd_src_over", sc, sa, dc, da] =>
    let r := pdSrcOver ⟨sc.toNat?.getD 0, sa.toNat?.getD 0⟩ ⟨dc.toNat?.getD 0, da.toNat?.getD 0⟩
    s!"{r.c} {r.a}"
  | ["unpremul_clamped", c, a] =>
    toString (unpremultiplyClamped (c.toNat?.getD 0) (a.toNat?.getD 0))
  | ["rop3", code, p, s, d] =>
    toString (evaluateRop3 (code.toNat?.getD 0) (p.toNat?.getD 0) (s.toNat?.getD 0) (d.toNat?.getD 0))
  | ["rgb_fir5", c, b, a] =>
    toString (glyphRgbFir5 (c.toNat?.getD 0) (b.toNat?.getD 0) (a.toNat?.getD 0))
  | ["flags_guarded", mvp, mode, color, tr] =>
    let raw := encodeFlagsGuarded (mvp == "1") (parseMode mode) (color == "1") (tr.toNat?.getD 0)
    let dec := decodeFlagsWgsl raw
    s!"{raw} {if dec.mvp then 1 else 0} {showMode dec.mode} {if dec.color then 1 else 0} {dec.transfer}"
  | ["round_class8", v, sz] =>
    toString (roundClass8 (v.toNat?.getD 0) (sz.toNat?.getD 256))
  | ["script_range_pack", s, e, v] =>
    let w := packScriptRange (s.toNat?.getD 0) (e.toNat?.getD 0) (v.toNat?.getD 0)
    s!"{w} {unpackRangeStart w} {unpackRangeEnd w} {unpackRangeVal w}"
  | ["scissor_intersect", ax, ay, aw, ah, bx, by_, bw, bh] =>
    let a : ScissorRect := ⟨ax.toNat?.getD 0, ay.toNat?.getD 0, aw.toNat?.getD 0, ah.toNat?.getD 0⟩
    let b : ScissorRect := ⟨bx.toNat?.getD 0, by_.toNat?.getD 0, bw.toNat?.getD 0, bh.toNat?.getD 0⟩
    let r := a.intersect b
    s!"{r.x} {r.y} {r.w} {r.h}"
  | ["level_cell", prevLvl, prevKey, newKey] =>
    let cell : CellState := ⟨prevLvl.toNat?.getD 0, prevKey.toNat?.getD 0⟩
    toString (requiredLevelForCell (some cell) (newKey.toNat?.getD 0))
  | ["hmtx_index", gid, num] =>
    toString (hmtxIndex (gid.toNat?.getD 0) (num.toNat?.getD 1))
  | ["minstd_schrage", s] =>
    toString (minstdSchrage (s.toNat?.getD 1))
  | ["dx_binding", st, k, slot] =>
    let stage := match st with | "vs" => DxStage.vs | "ps" => DxStage.ps | "gs" => DxStage.gs | _ => DxStage.cs
    let kind := match k with | "cbv" => DxKind.cbv | "srv" => DxKind.srv | "sampler" => DxKind.sampler | _ => DxKind.uav
    toString (dxNativeBinding stage kind (slot.toNat?.getD 0))
  | ["tile_addr", mode, coord, sz] =>
    match tileAddress (mode.toNat?.getD 0) (coord.toInt?.getD 0) (sz.toNat?.getD 1) with
    | some idx => toString idx
    | none     => "none"
  | ["shadow_pack", x] =>
    let xv := x.toNat?.getD 0
    s!"{shadowPackTexel xv} {shadowPackLane xv}"
  | ["halfplane_cross", a, b, y] =>
    toString (halfPlaneCross (a.toInt?.getD 0) (b.toInt?.getD 0) (y.toInt?.getD 0))
  | ["shader_count"] =>
    toString allProGpuShaders.length
  | ["text_unit_count"] =>
    toString allProGpuTextUnits.length
  | ["bidi_visual_valid", lvl] =>
    if bidiVisualLevelValid (lvl.toNat?.getD 255) then "1" else "0"
  | ["grapheme_index", cp, s1] =>
    let c := cp.toNat?.getD 0
    let st := s1.toNat?.getD 0
    s!"{graphemeStage1Index c} {graphemeStage2Index c st}"
  | ["utf16_surrogate", cp] =>
    let c := cp.toNat?.getD 65536
    let hi := utf16HighSurrogate c
    let lo := utf16LowSurrogate c
    s!"{hi} {lo} {utf16DecodeSurrogate hi lo}"
  | ["hangul_pack", low, feat] =>
    let w := packHangulFlags (low.toNat?.getD 0) (feat.toNat?.getD 0)
    s!"{w} {unpackHangulFeat w} {clearHangulFlags w}"
  | ["stch_clamp", raw, base, rep] =>
    toString (stchClampedCopies (raw.toNat?.getD 0) (base.toNat?.getD 0) (rep.toNat?.getD 1))
  | ["simd_add_ovf", a, b] =>
    let av := BitVec.ofInt 32 (a.toInt?.getD 0)
    let bv := BitVec.ofInt 32 (b.toInt?.getD 0)
    if simdI32AddOverflow av bv then "1" else "0"
  | ["layout_cap", cnt, trim] =>
    toString (layoutGlyphCapacity (cnt.toNat?.getD 0) (trim == "1"))
  | ["tab_advance", pos, iv] =>
    toString (tabAdvance (pos.toNat?.getD 0) (iv.toNat?.getD 1))
  | ["tom_track", pos, es, oldL, newL, grav] =>
    let g := if grav == "1" then RangeGravity.forward else RangeGravity.backward
    toString (tomTrackBoundary (pos.toNat?.getD 0) (es.toNat?.getD 0) (oldL.toNat?.getD 0) (newL.toNat?.getD 0) g)
  | ["cmap12_valid", groups, len] =>
    if cmap12HeaderValid (groups.toNat?.getD 0) (len.toNat?.getD 0) then "1" else "0"
  | ["avar_clamp", v] =>
    toString (clampF2Dot14 (v.toInt?.getD 0))
  | ["ft_mul_fix", v, s] =>
    toString (ftMulFix (v.toInt?.getD 0) (s.toInt?.getD 65536))
  | ["round_half_pos", x] =>
    toString (roundHalfPosInf26_6 (x.toInt?.getD 0))
  | ["quarter_phase", x4] =>
    let (px, ph) := quarterPixelDecompose (x4.toInt?.getD 0)
    s!"{px} {ph}"
  | ["sfnt_checksum", sum] =>
    toString (computeHeadCheckSumAdjustment (sum.toNat?.getD 0))
  | ["codebase_unit_count"] =>
    toString ProGpuLean.Catalogs.CodebaseCatalog.allProGpuCodebaseUnits.length
  | ["effect_ping_pong", src, isShadow] =>
    let s := ProGpuLean.Src.ProGPURust.Root.Root.planEffectStep (src.toNat?.getD 3) (isShadow == "1")
    s!"{s.source} {s.horizontal} {s.vertical} {s.output}"
  | ["buffer_capacity", cur, req, init, maxB] =>
    match ProGpuLean.Core.Models.SceneGraphAndCompositor.calcBufferCapacity (cur.toNat?.getD 0) (req.toNat?.getD 0) (init.toNat?.getD 0) (maxB.toNat?.getD 0) with
    | some c => toString c
    | none   => "err"
  | ["mil_valid", b, rem] =>
    if ProGpuLean.Src.ProGPURust.NativeScene.Mil.milPacketValid (b.toNat?.getD 0) (rem.toNat?.getD 0) then "1" else "0"
  | ["hit_page_layout", p, n, idx, seg] =>
    let (nO, iO, sO, tot) := ProGpuLean.Src.ProGPURust.Root.Root.hitPageLayout (p.toNat?.getD 0) (n.toNat?.getD 0) (idx.toNat?.getD 0) (seg.toNat?.getD 0)
    s!"{nO} {iO} {sO} {tot}"
  | ["wavefront_grid", w, h] =>
    let c := ProGpuLean.Src.ProGPUCompute.Root.wavefrontGridDim (w.toNat?.getD 0)
    let r := ProGpuLean.Src.ProGPUCompute.Root.wavefrontGridDim (h.toNat?.getD 0)
    s!"{c} {r} {c * r}"
  | ["canvas_axis", m1, m3, m6, m7, m8] =>
    if ProGpuLean.Src.ProGPURust.Canvas.Root.canvasMatrixIsAxisAligned (m1.toInt?.getD 0) (m3.toInt?.getD 0) (m6.toInt?.getD 0) (m7.toInt?.getD 0) (m8.toInt?.getD 1) then "1" else "0"
  | ["zlib_valid", cmf, flg] =>
    if ProGpuLean.Src.ProGPUNative.Compression.Root.zlibHeaderValid (cmf.toNat?.getD 0) (flg.toNat?.getD 0) then "1" else "0"
  | ["adam7_total", w, h] =>
    toString (ProGpuLean.Src.ProGPURust.Image.Png.adam7TotalPixels (w.toNat?.getD 0) (h.toNat?.getD 0))
  | ["paeth", a, b, c] =>
    toString (ProGpuLean.Src.ProGPURust.Image.Png.paethPredictor (a.toInt?.getD 0) (b.toInt?.getD 0) (c.toInt?.getD 0))
  | ["gif_lzw_ok", m] =>
    if ProGpuLean.Src.ProGPURust.Image.NativeCodec.gifLzwInitOk (m.toNat?.getD 0) then "1" else "0"
  | ["premul_u8", v, a] =>
    toString (ProGpuLean.Src.ProGPURust.Image.Raster.premulFast (v.toNat?.getD 0) (a.toNat?.getD 0))
  | ["d3d9_reg_type", tok] =>
    toString (ProGpuLean.Src.ProGPURust.ShaderEffect.Root.d3d9RegType (tok.toNat?.getD 0))
  | ["align_row_256", w, bpp] =>
    toString (ProGpuLean.Src.ProGPUBackend.Root.alignUp256 ((w.toNat?.getD 0) * (bpp.toNat?.getD 0)))
  | ["mip_dim", d, m] =>
    toString (ProGpuLean.Src.ProGPUBackend.Root.getMipDimension (d.toNat?.getD 0) (m.toNat?.getD 0))
  | ["media_frame_ts", f, sr] =>
    toString (ProGpuLean.Src.ProGPUMedia.Audio.splitFrameTimestampUs (f.toNat?.getD 0) (sr.toNat?.getD 1))
  | ["win2d_fits_i32", v] =>
    if ProGpuLean.Src.ProGPUWin2D.Root.win2dFitsInt32 (v.toInt?.getD 0) then "1" else "0"
  | ["wgsl_escape", ident] =>
    ProGpuLean.Src.ProGPUTranspiler.Root.escapeWgslIdentifier ident
  | ["safe_zoom", s, e] =>
    let (zs, ze) := ProGpuLean.Src.ProGPUWinUICharts.Root.safeZoomRange (s.toInt?.getD 0) (e.toInt?.getD 10000)
    s!"{zs} {ze}"
  | ["hipow2", n] =>
    toString (ProGpuLean.Src.ProGPUVirtualization.Root.highestPow2AtMost (n.toNat?.getD 0))
  | ["euclid_aa_sq", dx, dy] =>
    let l2 := ProGpuLean.Src.ProGPUBackend.ShadersPart02.euclidFilterWidthSq (dx.toInt?.getD 0) (dy.toInt?.getD 0)
    let l1 := ProGpuLean.Src.ProGPUBackend.ShadersPart02.l1FilterWidth (dx.toInt?.getD 0) (dy.toInt?.getD 0)
    s!"{l2} {l1}"
  | ["linear_aa_cov", dist, fw, scale] =>
    toString (ProGpuLean.Src.ProGPUNative.Shaders.RootPart02.linearAaCoverage (dist.toInt?.getD 0) (fw.toNat?.getD 1) (scale.toNat?.getD 255))
  | ["corner_clamp_safe", r, hw, hh] =>
    toString (ProGpuLean.Src.ProGPURust.NativeScene.EnginePart03.safeCornerRadiusClamp (r.toInt?.getD 0) (hw.toInt?.getD 0) (hh.toInt?.getD 0))
  | ["glyph_precull_exact", gx, gy, x0, y0, x1, y1, scX0, scY0, scX1, scY1] =>
    if ProGpuLean.Src.ProGPURust.NativeScene.EnginePart03.glyphBoundsIntersectsScissor
        (gx.toInt?.getD 0) (gy.toInt?.getD 0)
        (x0.toInt?.getD 0) (y0.toInt?.getD 0) (x1.toInt?.getD 0) (y1.toInt?.getD 0)
        (scX0.toInt?.getD 0) (scY0.toInt?.getD 0) (scX1.toInt?.getD 0) (scY1.toInt?.getD 0)
    then "1" else "0"
  | ["align8", v] =>
    toString (ProGpuLean.Bindings.Rust.ProGPUNative.Root.align8 (v.toNat?.getD 0))
  | ["win32_len", v] =>
    match ProGpuLean.Src.ProGPURust.WindowsPath.Root.win32Length (v.toNat?.getD 0) with
    | some n => toString n
    | none => "err"
  | ["dupenv_slice", st, isNull, rawLen, maxIsize] =>
    match ProGpuLean.Src.ProGPURust.WindowsPath.Root.dupenvSliceLen (st.toInt?.getD 0) (isNull == "1") (rawLen.toNat?.getD 0) (maxIsize.toNat?.getD 0) with
    | some n => toString n
    | none => "none"
  | ["browser_grow", cap, len, sz] =>
    match ProGpuLean.Src.ProGPUNative.Browser.Npm.Root.browserWriterGrow (cap.toNat?.getD 0) (len.toNat?.getD 0) (sz.toNat?.getD 0) with
    | some n => toString n
    | none => "err"
  | ["dx12_rid", rid] =>
    if ProGpuLean.Src.ProGPUBackendDx12.RootPart01.dx12RidSelected rid then "1" else "0"
  | ["adler32_step", s1, s2, b] =>
    let (s1', s2') := ProGpuLean.Src.ProGPUTestsHeadless.Root.adler32Step (s1.toNat?.getD 1) (s2.toNat?.getD 0) (b.toNat?.getD 0)
    toString (ProGpuLean.Src.ProGPUTestsHeadless.Root.adler32Pack s1' s2')
  | ["hex_nibble", n] =>
    toString (ProGpuLean.Src.SkiaSharp.Root.expandHexNibble (n.toNat?.getD 0))
  | ["dash_eff", n] =>
    toString (ProGpuLean.Src.ProGPUNative.Geometry.Root.effectiveDashCount (n.toNat?.getD 1))
  | ["wg16", sz] =>
    toString (ProGpuLean.Src.ProGPURust.Effects.Root.effectsWorkgroups16 (sz.toNat?.getD 1))
  | ["rgb8_luma", r, g, b] =>
    toString (ProGpuLean.Src.ProGPURust.Tests.Root.rgb8Luma (r.toNat?.getD 0) (g.toNat?.getD 0) (b.toNat?.getD 0))
  | ["ui_batch_savings", n] =>
    let k := n.toNat?.getD 0
    toString (k * ProGpuLean.Performance.BatchingAndBandwidth.solidBoxInstanceBytes -
              k * ProGpuLean.Performance.BatchingAndBandwidth.uiBatchInstanceBytes)
  | ["quad_batches", q] =>
    toString (ProGpuLean.Performance.BatchingAndBandwidth.divCeil (q.toNat?.getD 0)
      ProGpuLean.Performance.BatchingAndBandwidth.maxBatchedImageQuads)
  | ["doubling_copies", k] =>
    toString (ProGpuLean.Performance.AllocationDispatchAndSpatialBounds.doublingCopySum (k.toNat?.getD 0))
  | ["pack_2x16", lo, hi] =>
    toString (ProGpuLean.Interconnected.AbiWireShaderBridge.pack2x16 (lo.toNat?.getD 0) (hi.toNat?.getD 0))
  | ["mipmap_total_pixels", base, levels] =>
    toString (ProGpuLean.Performance.MemoryAndPipelineComplexity.mipPyramidPixels (base.toNat?.getD 0) (levels.toNat?.getD 0))
  | ["scratch_vram_saved", lw, lh, tw, th] =>
    let reqW := ProGpuLean.Interconnected.RetainedLayerMaskAndScratchExtent.scratchReqDim (lw.toNat?.getD 0)
    let reqH := ProGpuLean.Interconnected.RetainedLayerMaskAndScratchExtent.scratchReqDim (lh.toNat?.getD 0)
    let full := ProGpuLean.Interconnected.RetainedLayerMaskAndScratchExtent.rgba8Bytes (tw.toNat?.getD 1) (th.toNat?.getD 1)
    let used := ProGpuLean.Interconnected.RetainedLayerMaskAndScratchExtent.rgba8Bytes reqW reqH
    toString (full - used)
  | ["draw_sort_key", lvl, fam] =>
    toString (ProGpuLean.Performance.LevelGridAndRangeUploadPerf.drawSortKey
      (lvl.toNat?.getD 0) (fam.toNat?.getD 0))
  | ["pack_f16_normal", bits] =>
    toString (ProGpuLean.Performance.LevelGridAndRangeUploadPerf.packF16NormalPayload
      (bits.toNat?.getD 0) ProGpuLean.Performance.LevelGridAndRangeUploadPerf.f32PackF16SatThresh)
  | ["align_up_sat", v, a, mx] =>
    toString (ProGpuLean.Performance.LevelGridAndRangeUploadPerf.alignUpSat
      (v.toNat?.getD 0) (a.toNat?.getD 1) (mx.toNat?.getD 0))
  | ["atlas_height_class", v] =>
    toString (ProGpuLean.Performance.AtlasPackingAndTextBidiBounds.heightClass8 (v.toNat?.getD 0) 4096)
  | ["atlas_height_class", v, atlasSz] =>
    toString (ProGpuLean.Performance.AtlasPackingAndTextBidiBounds.heightClass8 (v.toNat?.getD 0) (atlasSz.toNat?.getD 4096))
  | ["subpixel_quarter", eighths] =>
    let (ipx, ph) := ProGpuLean.Performance.AtlasPackingAndTextBidiBounds.quantizeQuarterPx (eighths.toNat?.getD 0)
    s!"{ipx} {ph}"
  | ["clip_pixel_extent", px] =>
    toString (ProGpuLean.Performance.WgslAnalyticClipAndShadowBounds.clipPixelExtentFixed (px.toInt?.getD 0))
  | ["drop_shadow_taps", r] =>
    let ri := r.toInt?.getD 0
    toString (ProGpuLean.Performance.ComputeDropShadowAndLightingBounds.dropShadowTaps2DFixed ri ri)
  | ["drop_shadow_taps", rx, ry] =>
    toString (ProGpuLean.Performance.ComputeDropShadowAndLightingBounds.dropShadowTaps2DFixed (rx.toInt?.getD 0) (ry.toInt?.getD 0))
  | ["readback_alloc_cap", cur, req] =>
    let (cap, realloc) := ProGpuLean.Performance.BackendReadbackAndRingSafety.readbackEnsureAllocCap
      (cur.toNat?.getD 0) (req.toNat?.getD 0)
    s!"{cap} {if realloc then 1 else 0}"
  | ["ieee_f32_class", bits] =>
    match ProGpuLean.Core.Models.Ieee754GpuMath.f32Classify (bits.toNat?.getD 0) with
    | .zero => "zero"
    | .subnormal => "subnormal"
    | .normal => "normal"
    | .inf => "inf"
    | .nan => "nan"
  | ["ieee_pack_f16", bits] =>
    toString (ProGpuLean.Core.Models.Ieee754GpuMath.packF16Exact (bits.toNat?.getD 0))
  | ["ieee_ulp_dist", a, b] =>
    toString (ProGpuLean.Core.Models.Ieee754GpuMath.ulpDistance (a.toNat?.getD 0) (b.toNat?.getD 0))
  | ["wgsl_winding_cov", w0, w1, g] =>
    toString (ProGpuLean.Src.ProGPUBackend.ComputeKernels.signedWindingCoverageByte
      (w0.toNat?.getD 0) (w1.toNat?.getD 0) (g.toNat?.getD 1))
  | ["wgsl_pcg_next", st] =>
    let s := ProGpuLean.Src.ProGPUBackend.ComputeKernels.pcgNextState (st.toNat?.getD 0)
    let w := ProGpuLean.Src.ProGPUBackend.ComputeKernels.pcgOutputWord s
    s!"{s} {w}"
  | ["wgsl_blur_taps", r] =>
    toString (ProGpuLean.Src.ProGPUCompute.BlurKernels.blurTapCount (r.toNat?.getD 0))
  | ["scene_scope_check", ops] =>
    let parsed := (ops.splitOn ",").filter (!·.isEmpty) |>.filterMap fun tok =>
      match tok with
      | "save" => some ProGpuLean.Src.ProGPUNative.Browser.Npm.ScenePacketBridge.ScopeOp.pushSave
      | "restore" => some ProGpuLean.Src.ProGPUNative.Browser.Npm.ScenePacketBridge.ScopeOp.popSave
      | "push_layer" => some ProGpuLean.Src.ProGPUNative.Browser.Npm.ScenePacketBridge.ScopeOp.pushLayer
      | "pop_layer" => some ProGpuLean.Src.ProGPUNative.Browser.Npm.ScenePacketBridge.ScopeOp.popLayer
      | _ => none
    match ProGpuLean.Src.ProGPUNative.Browser.Npm.ScenePacketBridge.runScopeOps [] parsed with
    | none => "err"
    | some [] => "ok"
    | some _ => "unclosed"
  | ["native_abi_const", key] =>
    match key with
    | "abi_version" => toString ProGpuLean.Src.ProGPUNative.Include.NativeAbiBridge.abiVersion
    | "stream_magic" => toString ProGpuLean.Src.ProGPUNative.Include.NativeAbiBridge.sceneStreamMagic
    | "max_stack" => toString ProGpuLean.Src.ProGPUNative.Include.NativeAbiBridge.maxStackDepth
    | "max_layers" => toString ProGpuLean.Src.ProGPUNative.Include.NativeAbiBridge.maxMaterializedLayers
    | "text_scalar_size" => toString ProGpuLean.Src.ProGPUBackendNative.ManagedContractBridge.nativeTextScalarSize
    | "text_feature_size" => toString ProGpuLean.Src.ProGPUBackendNative.ManagedContractBridge.nativeTextFeatureSize
    | "text_glyph_size" => toString ProGpuLean.Src.ProGPUBackendNative.ManagedContractBridge.nativeTextShapingGlyphSize
    | "engine_flags_mask" => toString (ProGpuLean.Src.ProGPUBackendNative.ManagedContractBridge.engineFlagBits.foldl Nat.lor 0)
    | _ => "err"
  | ["adapter_score", tyS, kindS, fbS, prefS] =>
    let ty := match tyS.toNat?.getD 0 with
      | 4 => ProGpuLean.Src.ProGPUBackend.Root.AdapterDeviceType.discreteGpu
      | 3 => .integratedGpu
      | 2 => .virtualGpu
      | 1 => .unknown
      | _ => .cpu
    let kind := match kindS.toNat?.getD 0 with
      | 1 => ProGpuLean.Src.ProGPUBackend.Root.SoftwareDriverKind.googleVrooom
      | 2 => .mesaLavapipe
      | 3 => .otherSoftware
      | _ => .none
    let pref := match prefS.toNat?.getD 0 with
      | 1 => ProGpuLean.Src.ProGPUBackend.Root.SoftwareDriverPref.preferVrooom
      | 2 => .preferLavapipe
      | 3 => .disallowSoftware
      | _ => .auto
    toString (ProGpuLean.Src.ProGPUBackend.Root.scoreAdapterCandidate ty kind (fbS == "1") pref)
  | ["hw_qualified", tyS, kindS] =>
    let ty := match tyS.toNat?.getD 0 with
      | 4 => ProGpuLean.Src.ProGPUBackend.Root.AdapterDeviceType.discreteGpu
      | 3 => .integratedGpu
      | 2 => .virtualGpu
      | 1 => .unknown
      | _ => .cpu
    let kind := match kindS.toNat?.getD 0 with
      | 1 => ProGpuLean.Src.ProGPUBackend.Root.SoftwareDriverKind.googleVrooom
      | 2 => .mesaLavapipe
      | 3 => .otherSoftware
      | _ => .none
    let tag := ProGpuLean.Src.ProGPUBackend.Root.softwareTelemetryTag ty kind
    let ok := ProGpuLean.Src.ProGPUBackend.Root.isHardwareQualificationAdmissible ty tag
    if ok then "1" else "0"
  | ["pgfc_total_bytes", passesS, labelsS, streamS, odS] =>
    toString (ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate.pgfcArchiveTotalBytes
      (passesS.toNat?.getD 0) (labelsS.toNat?.getD 0) (streamS.toNat?.getD 0) (odS.toNat?.getD 0))
  | ["timestamp_pair", pS, maxS] =>
    match ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate.allocateTimestampPair
      (pS.toNat?.getD 0) (maxS.toNat?.getD 0) with
    | some (b, e) => s!"{b} {e}"
    | none => "none"
  | ["timestamp_dur_ns", bS, eS, pNumS, pDenS] =>
    toString (ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate.timestampDurationNs
      (bS.toNat?.getD 0) (eS.toNat?.getD 0) (pNumS.toNat?.getD 1) (pDenS.toNat?.getD 1))
  | ["overdraw_accum", accS, wS] =>
    let d := ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate.accumulateOverdrawPixel
      (accS.toNat?.getD 0) (wS.toNat?.getD 0)
    match overdrawBucket d with
    | some idx => s!"{d} {idx}"
    | none => s!"{d} none"
  | ["budget_util_bps", ownedS, maxGpuS] =>
    toString (ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate.utilizationBps
      (ownedS.toNat?.getD 0) (maxGpuS.toNat?.getD 0))
  | ["budget_within_limits", maxGpuS, maxStgS, suspS, maxDurS, maxOdS, maxMeanS, ownedS, stgS, durS, odS, meanS] =>
    let pol : ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate.BudgetPolicy := {
      maxGpuBytes := maxGpuS.toNat?.getD 0,
      maxStagingBytes := maxStgS.toNat?.getD 0,
      suspendTargetBytes := suspS.toNat?.getD 0,
      maxDurationNs := maxDurS.toNat?.getD 0,
      maxOverdrawDepth := maxOdS.toNat?.getD 0,
      maxMeanOverdrawMilli := maxMeanS.toNat?.getD 0
    }
    if ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate.budgetWithinLimits pol
        (ownedS.toNat?.getD 0) (stgS.toNat?.getD 0) (durS.toNat?.getD 0)
        (odS.toNat?.getD 0) (meanS.toNat?.getD 0)
    then "1" else "0"
  | ["replay_gate_passes", bStS, bPgS, bOdS, bFbS, bTxtS, bGeoS, rStS, rPgS, rOdS, rFbS, rTxtS, rGeoS, bOkS, reqFS] =>
    let base : ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate.ReplayDigest := {
      streamHash := bStS.toNat?.getD 0,
      passGraphHash := bPgS.toNat?.getD 0,
      overdrawHash := bOdS.toNat?.getD 0,
      framebufferHash := bFbS.toNat?.getD 0,
      textProofDigest := bTxtS.toNat?.getD 0,
      geometryProofDigest := bGeoS.toNat?.getD 0
    }
    let rep : ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate.ReplayDigest := {
      streamHash := rStS.toNat?.getD 0,
      passGraphHash := rPgS.toNat?.getD 0,
      overdrawHash := rOdS.toNat?.getD 0,
      framebufferHash := rFbS.toNat?.getD 0,
      textProofDigest := rTxtS.toNat?.getD 0,
      geometryProofDigest := rGeoS.toNat?.getD 0
    }
    if ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate.replayGatePasses base rep
        (bOkS == "1") (reqFS == "1")
    then "1" else "0"
  | _ => s!"ERR unknown_command:{line.trimAscii.toString}"

def main : IO Unit := do
  let stdin ← IO.getStdin
  let stdout ← IO.getStdout
  repeat do
    let line ← stdin.getLine
    if line.isEmpty then break
    let trimmed := line.trimAscii.toString
    if !trimmed.isEmpty then
      stdout.putStrLn (handleLine trimmed)
      stdout.flush
