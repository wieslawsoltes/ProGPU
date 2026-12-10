import Lean
import ProGpuLean

/-!
  # ProGpuLean Kernel Axiom Auditor & Law Catalog Generator (`progpu-audit`)

  Loads the compiled `ProGpuLean` Lean 4 environment, verifies every registered law
  and every theorem in the `ProGpuLean` namespace uses ONLY Lean's standard kernel
  axioms (`propext`, `Classical.choice`, `Quot.sound`) — ZERO `sorryAx`, ZERO
  `Lean.trustCompiler`, ZERO custom axioms — and emits `laws-manifest.json` + `LAWS.md`.
-/

open Lean

private def allowedAxioms : List Name :=
  [``propext, ``Classical.choice, ``Quot.sound]

private def collectTheoremAxioms (env : Environment) (declName : Name) : IO (Array Name) := do
  let (_, st) := (CollectAxioms.collect declName).run env {}
  return st.axioms

private def parseName (s : String) : Name :=
  (s.splitOn ".").foldl (fun acc part => Name.str acc part) Name.anonymous

private def jsonEscape (s : String) : String :=
  s.replace "\\" "\\\\" |>.replace "\"" "\\\"" |>.replace "\n" "\\n"

private def formatManifestJson (rows : List (ProGpuLean.LawEntry × List String)) : String :=
  let items := rows.map fun (law, axs) =>
    let axJson := "[" ++ String.intercalate ", " (axs.map fun a => s!"\"{jsonEscape a}\"") ++ "]"
    "  {\n" ++
    s!"    \"theorem\": \"{jsonEscape law.theoremName}\",\n" ++
    s!"    \"subsystem\": \"{jsonEscape law.subsystem}\",\n" ++
    s!"    \"sourceFile\": \"{jsonEscape law.sourceFile}\",\n" ++
    s!"    \"sourceLines\": \"{jsonEscape law.sourceLines}\",\n" ++
    s!"    \"summary\": \"{jsonEscape law.summary}\",\n" ++
    s!"    \"axioms\": {axJson}\n" ++
    "  }"
  "{\n" ++
  "  \"suite\": \"ProGpuLean\",\n" ++
  "  \"leanVersion\": \"4.14.0\",\n" ++
  s!"  \"lawCount\": {rows.length},\n" ++
  "  \"laws\": [\n" ++
  String.intercalate ",\n" items ++
  "\n  ]\n}\n"

private def formatLawsMarkdown (rows : List (ProGpuLean.LawEntry × List String)) : String :=
  let header :=
    "# ProGPU-Lean Verified Laws Catalog\n\n" ++
    s!"> Auto-generated and kernel-audited by `progpu-audit` (`Lean 4.14.0`). Total registered laws: **{rows.length}** (0 `sorry`, 0 custom axioms).\n\n" ++
    "| Subsystem | Theorem | Source Anchor | Axioms | Summary |\n" ++
    "|---|---|---|---|---|\n"
  let body := rows.map fun (law, axs) =>
    let axStr := if axs.isEmpty then "`none` (constructive)" else String.intercalate ", " (axs.map fun a => s!"`{a}`")
    s!"| {law.subsystem} | `{law.theoremName}` | `{law.sourceFile}:{law.sourceLines}` | {axStr} | {law.summary} |"
  header ++ String.intercalate "\n" body ++ "\n"

def main (args : List String) : IO UInt32 := do
  initSearchPath (← findSysroot)
  let env ← importModules #[{ module := `ProGpuLean }] {} 0
  let mut failures : List String := []
  let mut auditedRows : List (ProGpuLean.LawEntry × List String) := []

  for law in ProGpuLean.Registry.allLaws do
    let n := parseName law.theoremName
    match env.find? n with
    | none =>
      failures := s!"MISSING theorem in environment: {law.theoremName}" :: failures
    | some _ =>
      let axs ← collectTheoremAxioms env n
      let axList := axs.toList
      let forbidden := axList.filter (fun a => !allowedAxioms.contains a)
      if !forbidden.isEmpty then
        failures := s!"FORBIDDEN AXIOMS in {law.theoremName}: {forbidden}" :: failures
      let axNames := (axList.map toString).mergeSort (· < ·)
      auditedRows := auditedRows ++ [(law, axNames)]

  let mut totalEnvTheorems : Nat := 0
  for (name, info) in env.constants.toList do
    if name.getRoot == `ProGpuLean then
      match info with
      | .thmInfo _ =>
        totalEnvTheorems := totalEnvTheorems + 1
        let axs ← collectTheoremAxioms env name
        let forbidden := axs.toList.filter (fun a => !allowedAxioms.contains a)
        if !forbidden.isEmpty then
          failures := s!"FORBIDDEN AXIOMS in env theorem {name}: {forbidden}" :: failures
      | _ => pure ()

  if !failures.isEmpty then
    IO.eprintln "[progpu-audit] FAILED:"
    for f in failures.reverse do
      IO.eprintln s!"  - {f}"
    return 1

  if args.contains "write" || args.contains "--write" then
    IO.FS.writeFile "laws-manifest.json" (formatManifestJson auditedRows)
    IO.FS.writeFile "LAWS.md" (formatLawsMarkdown auditedRows)
    IO.println "[progpu-audit] Wrote laws-manifest.json and LAWS.md"

  IO.println s!"[progpu-audit] PASS: {auditedRows.length} registered laws audited ({totalEnvTheorems} total ProGpuLean theorems), 0 sorry, 0 forbidden axioms."
  return 0
