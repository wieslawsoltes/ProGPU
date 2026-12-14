import ProGpuLean.Src.ProGPURust.NativeScene.DamageChunkCullingAndNan
import ProGpuLean.Src.ProGPURust.NativeScene.NestedLayerReentrancy
import ProGpuLean.Src.ProGPURust.Text.GlyphAtlasIdleDrain
import ProGpuLean.Src.ProGPURust.NativeScene.AsyncFrameGenerationImmunity
import ProGpuLean.Src.ProGPURust.Text.CrlfMonoidAndClusterAnchors

/-!
  # ProGpuLean Conformance Vector Exporter (`ExportConformance.lean`)

  Evaluates kernel-verified executable Lean 4 specifications across ProGPU's audited
  high-risk subsystems and emits deterministic JSON fixtures to stdout
  (or `conformance_vectors.json` when `--write <path>` is passed).

  Replayed directly by live Rust `cargo test` conformance tests in:
  - `src/ProGPU.Rust/src/lean_formal_tests.rs`
-/

open ProGpuLean.Src.ProGPURust.NativeScene.DamageChunkCullingAndNan
open ProGpuLean.Src.ProGPURust.NativeScene.NestedLayerReentrancy
open ProGpuLean.Src.ProGPURust.Text.GlyphAtlasIdleDrain
open ProGpuLean.Src.ProGPURust.NativeScene.AsyncFrameGenerationImmunity
open ProGpuLean.Src.ProGPURust.Text.CrlfMonoidAndClusterAnchors

private def boolJson (b : Bool) : String := if b then "true" else "false"
private def natListJson (xs : List Nat) : String :=
  "[" ++ String.intercalate ", " (xs.map toString) ++ "]"
private def rectJson (r : IRect) : String :=
  s!"\{\"l\": {r.l}, \"t\": {r.t}, \"r\": {r.r}, \"b\": {r.b}}"

private def formatJson : String := Id.run do
  -- 1. Damage collapse, partial trailing chunk upload, NaN scissor, outward snap
  let nineRects : List IRect := (List.range 9).map fun (i : Nat) =>
    let x : Int := Int.ofNat i * 12
    ⟨x, x, x + 6, x + 6⟩
  let collapsed9 := collapseDamage 8 nineRects
  let uploadLens : List Nat := [1, 255, 256, 257, 2047, 2048, 2049, 5000]
  let uploadRows := uploadLens.map fun n =>
    let c256 := chunkCount RANGE_UPLOAD_BLOCK n
    let c2048 := chunkCount PAGE_HASH_CHUNK_BYTES n
    s!"      \{\"totalLen\": {n}, \"blocks256\": {c256}, \"last256End\": {chunkEnd RANGE_UPLOAD_BLOCK (c256 - 1) n}, \"pages2048\": {c2048}, \"last2048End\": {chunkEnd PAGE_HASH_CHUNK_BYTES (c2048 - 1) n}}"
  let (nanRightOk, nanRightX, nanRightW) := resolveScissorFixed (.finite 500) .nan
  let (nanLeftOk, nanLeftX, nanLeftW) := resolveScissorFixed .nan (.finite 1000)
  let (bugOk, bugX, bugW) := resolveScissorBuggy (.finite 500) .nan
  let (goodOk, goodX, goodW) := resolveScissorFixed (.finite 100) (.finite 500)
  let snapCases : List (Int × Int) := [(-8, -2), (-15, 15), (0, 10), (12, 58)]
  let snapRows := snapCases.map fun (l, r) =>
    s!"      \{\"leftTenths\": {l}, \"rightTenths\": {r}, \"floorLeft\": {floorTenths l}, \"ceilRight\": {ceilTenths r}}"

  -- 2. Nested layer re-entrancy & GroupTree cache reset & LayerSlot grow-only
  let cacheResetGpu := resolveBrushGpu resetStreamCache 0 22
  let cacheStaleGpu := resolveBrushGpu ⟨0, 11, 0, 99⟩ 0 22
  let slotGrowCap := foldGrowOnly 0 [400, 100]

  -- 3. Glyph atlas 8px shelf packing & abandon drain
  let shelfHeights : List Nat := [1, 8, 9, 16, 17, 32]
  let shelfRows := shelfHeights.map fun h =>
    s!"      \{\"glyphHeight\": {h}, \"shelfHeight\": {shelfHeightClass h 256}}"
  let atlasAfter := runAtlasDrain ⟨5, 1, 0, 0, 0⟩
    [.queueGlyph, .queueGlyph, .evictOldFrame 5, .evictOldFrame 2, .abandonFlushGuard]

  -- 4. Async fence, device-lost generation, pipeline cache unwind guard
  let asyncAfter := runAsyncGpu ⟨0, 0, false, 0, none⟩
    [.submitTicketDone 5, .submitTicketDone 3, .startHitQuery, .startHitQuery,
     .hitQueryComplete 2 200, .hitQueryComplete 1 100, .triggerDeviceLost, .triggerDeviceLost]
  let asyncVal := asyncAfter.acceptedValue.getD 0
  let pipePanic := completeWithGuard ⟨true, false, 0⟩ .panicked

  -- 5. CRLF monoid & UTF-16 surrogate cluster extent
  let crlfCases : List (List Nat × List Nat) :=
    [([13], [10]), ([65, 13], [10, 66]), ([13, 13], [10, 10]), ([10], [13]), ([65, 66], [67, 68])]
  let crlfRows := crlfCases.map fun (a, b) =>
    let joined := joinCrlf (scanCrlf a) (scanCrlf b)
    let full := scanCrlf (a ++ b)
    s!"      \{\"left\": {natListJson a}, \"right\": {natListJson b}, \"len\": {joined.len}, \"breaks\": {joined.breaks}, \"matchesFull\": {boolJson (joined == full)}}"

  return "{\n" ++
    "  \"suite\": \"ProGpuLean\",\n" ++
    "  \"schemaVersion\": 1,\n" ++
    "  \"damageChunkCullingAndNan\": {\n" ++
    s!"    \"collapsed9Count\": {collapsed9.length},\n" ++
    s!"    \"collapsed9Rect\": {match collapsed9 with | [r] => rectJson r | _ => "null"},\n" ++
    s!"    \"rangeUploadBlock\": {RANGE_UPLOAD_BLOCK},\n" ++
    s!"    \"pageHashChunkBytes\": {PAGE_HASH_CHUNK_BYTES},\n" ++
    "    \"partialChunkCases\": [\n" ++ String.intercalate ",\n" uploadRows ++ "\n    ],\n" ++
    s!"    \"nanRightFixed\": \{\"drawable\": {boolJson nanRightOk}, \"x\": {nanRightX.toNat}, \"width\": {nanRightW.toNat}},\n" ++
    s!"    \"nanLeftFixed\": \{\"drawable\": {boolJson nanLeftOk}, \"x\": {nanLeftX.toNat}, \"width\": {nanLeftW.toNat}},\n" ++
    s!"    \"nanRightBuggyWitness\": \{\"drawable\": {boolJson bugOk}, \"x\": {bugX.toNat}, \"width\": {bugW.toNat}},\n" ++
    s!"    \"finiteScissor\": \{\"drawable\": {boolJson goodOk}, \"x\": {goodX.toNat}, \"width\": {goodW.toNat}},\n" ++
    "    \"outwardSnapCases\": [\n" ++ String.intercalate ",\n" snapRows ++ "\n    ]\n" ++
    "  },\n" ++
    "  \"nestedLayerReentrancy\": {\n" ++
    s!"    \"maxStackDepth\": {MAX_STACK_DEPTH},\n" ++
    s!"    \"maxMaterializedLayers\": {MAX_MATERIALIZED_LAYERS},\n" ++
    s!"    \"groupTreeResetBrushGpu\": {cacheResetGpu},\n" ++
    s!"    \"groupTreeStaleBrushWitness\": {cacheStaleGpu},\n" ++
    s!"    \"layerSlotGrowOnlyWidth\": {slotGrowCap}\n" ++
    "  },\n" ++
    "  \"glyphAtlasIdleDrain\": {\n" ++
    s!"    \"perimeter\": {ATLAS_PERIMETER},\n" ++
    s!"    \"gutter\": {ATLAS_GUTTER},\n" ++
    "    \"shelfHeightCases\": [\n" ++ String.intercalate ",\n" shelfRows ++ "\n    ],\n" ++
    s!"    \"abandonPendingCount\": {atlasAfter.pendingCount},\n" ++
    s!"    \"abandonGeneration\": {atlasAfter.generation},\n" ++
    s!"    \"abandonEvictionCount\": {atlasAfter.evictionCount},\n" ++
    s!"    \"abandonPendingDrain\": {atlasAfter.pendingDrain}\n" ++
    "  },\n" ++
    "  \"asyncFrameGenerationImmunity\": {\n" ++
    s!"    \"monotonicCompletedTicket\": {asyncAfter.completedTicket},\n" ++
    s!"    \"staleHitQueryAcceptedValue\": {asyncVal},\n" ++
    s!"    \"terminalDeviceLostGen\": {asyncAfter.deviceGen},\n" ++
    s!"    \"pipelinePanicInFlight\": {boolJson pipePanic.inFlight},\n" ++
    s!"    \"pipelinePanicNotifyCount\": {pipePanic.waitNotify}\n" ++
    "  },\n" ++
    "  \"crlfMonoidAndClusterAnchors\": {\n" ++
    "    \"crlfBoundaryCases\": [\n" ++ String.intercalate ",\n" crlfRows ++ "\n    ],\n" ++
    s!"    \"surrogateClusterEnd\": {clusterEndExact 0 2},\n" ++
    s!"    \"bmpClusterEnd\": {clusterEndExact 5 1}\n" ++
    "  }\n" ++
    "}\n"

def main (args : List String) : IO UInt32 := do
  let payload := formatJson
  match args with
  | ["--write", path] =>
    IO.FS.writeFile path payload
    IO.println s!"[progpu-conformance] Wrote {path}"
    return 0
  | [] =>
    IO.print payload
    return 0
  | _ =>
    IO.eprintln "Usage: export_conformance [--write <output-path>]"
    return 1
