import Lean
import ProGpuLean.Registry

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

private def moduleOfDecl (env : Environment) (declName : Name) : String :=
  match env.getModuleIdxFor? declName with
  | some idx =>
    let mods := env.allImportedModuleNames
    if h : idx.toNat < mods.size then toString (mods[idx.toNat]'h) else ""
  | none => ""

private def leanFileOfModule (modName : String) : String :=
  if modName.isEmpty then "" else "formal/" ++ modName.replace "." "/" ++ ".lean"

private def formatManifestJson (rows : List (ProGpuLean.LawEntry × String × List String)) (totalTheorems : Nat) : String :=
  let items := rows.map fun (law, modName, axs) =>
    let axJson := "[" ++ String.intercalate ", " (axs.map fun a => s!"\"{jsonEscape a}\"") ++ "]"
    let leanFile := leanFileOfModule modName
    "  {\n" ++
    s!"    \"theorem\": \"{jsonEscape law.theoremName}\",\n" ++
    s!"    \"leanModule\": \"{jsonEscape modName}\",\n" ++
    s!"    \"leanFile\": \"{jsonEscape leanFile}\",\n" ++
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
  s!"  \"totalTheorems\": {totalTheorems},\n" ++
  "  \"laws\": [\n" ++
  String.intercalate ",\n" items ++
  "\n  ]\n}\n"

private def formatLawsMarkdown (rows : List (ProGpuLean.LawEntry × String × List String)) : String :=
  let header :=
    "# ProGPU-Lean Verified Laws Catalog\n\n" ++
    s!"> Auto-generated and kernel-audited by `progpu-audit` (`Lean 4.14.0`). Total registered laws: **{rows.length}** (0 `sorry`, 0 custom axioms).\n\n" ++
    "| Subsystem | Theorem | Proof Module | Source Anchor | Axioms | Summary |\n" ++
    "|---|---|---|---|---|---|\n"
  let body := rows.map fun (law, modName, axs) =>
    let axStr := if axs.isEmpty then "`none` (constructive)" else String.intercalate ", " (axs.map fun a => s!"`{a}`")
    s!"| {law.subsystem} | `{law.theoremName}` | `{modName}` | `{law.sourceFile}:{law.sourceLines}` | {axStr} | {law.summary} |"
  header ++ String.intercalate "\n" body ++ "\n"

def main (args : List String) : IO UInt32 := do
  initSearchPath (← findSysroot)
  let env ← importModules #[{ module := `ProGpuLean }] {} 0
  let mut failures : Array String := #[]
  let mut auditedRows : Array (ProGpuLean.LawEntry × String × List String) := #[]

  for law in ProGpuLean.Registry.allLaws do
    let n := parseName law.theoremName
    match env.find? n with
    | none =>
      failures := failures.push s!"MISSING theorem in environment: {law.theoremName}"
    | some _ =>
      let axs ← collectTheoremAxioms env n
      let axList := axs.toList
      let forbidden := axList.filter (fun a => !allowedAxioms.contains a)
      if !forbidden.isEmpty then
        failures := failures.push s!"FORBIDDEN AXIOMS in {law.theoremName}: {forbidden}"
      let axNames := (axList.map toString).mergeSort (· < ·)
      let modName := moduleOfDecl env n
      auditedRows := auditedRows.push (law, modName, axNames)

  let envThms : Array Name := env.constants.fold (init := #[]) fun acc name info =>
    if name.getRoot == `ProGpuLean then
      match info with
      | .thmInfo _ => acc.push name
      | _ => acc
    else acc
  let totalEnvTheorems : Nat := envThms.size
  let (_, sweepSt) := (envThms.forM CollectAxioms.collect).run env {}
  let sweepForbidden := sweepSt.axioms.toList.filter (fun a => !allowedAxioms.contains a)
  if !sweepForbidden.isEmpty then
    for name in envThms do
      let axs ← collectTheoremAxioms env name
      let forbidden := axs.toList.filter (fun a => !allowedAxioms.contains a)
      if !forbidden.isEmpty then
        failures := failures.push s!"FORBIDDEN AXIOMS in env theorem {name}: {forbidden}"

  if !failures.isEmpty then
    IO.eprintln "[progpu-audit] FAILED:"
    for f in failures do
      IO.eprintln s!"  - {f}"
    return 1

  let rowsList := auditedRows.toList
  if args.contains "write" || args.contains "--write" then
    IO.FS.writeFile "laws-manifest.json" (formatManifestJson rowsList totalEnvTheorems)
    IO.FS.writeFile "LAWS.md" (formatLawsMarkdown rowsList)
    IO.println "[progpu-audit] Wrote laws-manifest.json and LAWS.md"

  IO.println s!"[progpu-audit] PASS: {auditedRows.size} registered laws audited ({totalEnvTheorems} total ProGpuLean theorems), 0 sorry, 0 forbidden axioms."
  return 0
