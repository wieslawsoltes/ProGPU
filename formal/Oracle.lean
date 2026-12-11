import ProGpuLean

/-!
  # ProGpuLean Executable Native Oracle (`progpu-oracle`)

  Runs formally verified ProGPU core functions over a fast line-delimited
  stdin/stdout protocol so Rust differential tests (`cargo test --no-default-features`)
  can cross-validate production Rust & WGSL contracts directly against the
  kernel-proven Lean 4 specifications.
-/

open ProGpuLean.Core
open ProGpuLean.Shaders
open ProGpuLean.Text
open ProGpuLean.Vector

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
  | _                         => none

private def handleLine (line : String) : String :=
  let parts := (line.trim.splitOn " ").filter (fun s => !s.isEmpty)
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
  | _ => s!"ERR unknown_command:{line.trim}"

def main : IO Unit := do
  let stdin ← IO.getStdin
  let stdout ← IO.getStdout
  repeat do
    let line ← stdin.getLine
    if line.isEmpty then break
    let trimmed := line.trim
    if !trimmed.isEmpty then
      stdout.putStrLn (handleLine trimmed)
      stdout.flush
