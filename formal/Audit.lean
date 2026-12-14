import Lean
import ProGpuLean.Registry

/-!
  # ProGpuLean Kernel Axiom Auditor & Law Catalog Generator (`Audit.lean`)

  Loads the compiled `ProGpuLean` Lean 4 environment, verifies every registered law
  and every theorem in the `ProGpuLean` namespace uses ONLY Lean's standard kernel
  axioms (`propext`, `Classical.choice`, `Quot.sound`) — ZERO `sorryAx`, ZERO
  `Lean.trustCompiler`, ZERO custom axioms — and emits `build/laws-manifest.json`
  and `build/LAWS.md` when invoked with `write` / `--write`.

  Uses a memoized DAG axiom collector (validated alongside a full built-in
  `CollectAxioms.collect` global sweep over all `ProGpuLean.*` theorems) so auditing
  thousands of laws runs in a few seconds.
-/

open Lean

private def allowedAxioms : List Name :=
  [``propext, ``Classical.choice, ``Quot.sound]

private def collectTheoremAxioms (env : Environment) (declName : Name) : IO (Array Name) := do
  let (_, st) := (CollectAxioms.collect declName).run env {}
  return st.axioms

private def mergeAxioms (a b : Array Name) : Array Name :=
  b.foldl (init := a) fun acc x => if acc.contains x then acc else acc.push x

private partial def collectMemoAux
    (env : Environment) (suiteRoot : Name)
    (cache : NameMap (Array Name)) (visiting : NameSet) (c : Name) :
    Array Name × NameMap (Array Name) :=
  match cache.find? c with
  | some axs => (axs, cache)
  | none =>
    if visiting.contains c then
      let (_, st) := (CollectAxioms.collect c).run env {}
      (st.axioms, cache)
    else if c.getRoot != suiteRoot then
      let (_, st) := (CollectAxioms.collect c).run env {}
      (st.axioms, cache.insert c st.axioms)
    else
      match env.find? c with
      | none => (#[], cache.insert c #[])
      | some (.axiomInfo _) => (#[c], cache.insert c #[c])
      | some (.quotInfo _) => (#[], cache.insert c #[])
      | some info =>
        let visiting' := visiting.insert c
        let deps : Array Name :=
          match info with
          | .defnInfo v => v.type.getUsedConstants ++ v.value.getUsedConstants
          | .thmInfo v => v.type.getUsedConstants ++ v.value.getUsedConstants
          | .opaqueInfo v => v.type.getUsedConstants ++ v.value.getUsedConstants
          | .ctorInfo v => v.type.getUsedConstants
          | .recInfo v => v.type.getUsedConstants
          | .inductInfo v => v.type.getUsedConstants
          | _ => #[]
        let (axs, cache') := deps.foldl (init := (#[], cache)) fun (acc, m) d =>
          let (dAxs, m') := collectMemoAux env suiteRoot m visiting' d
          (mergeAxioms acc dAxs, m')
        (axs, cache'.insert c axs)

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

private def formatManifestJson (rows : Array (ProGpuLean.Core.LawEntry.LawEntry × String × List String)) (totalTheorems : Nat) : String := Id.run do
  let mut out :=
    "{\n" ++
    "  \"suite\": \"ProGpuLean\",\n" ++
    "  \"leanVersion\": \"4.14.0\",\n" ++
    s!"  \"lawCount\": {rows.size},\n" ++
    s!"  \"totalTheorems\": {totalTheorems},\n" ++
    "  \"laws\": [\n"
  let mut first := true
  for (law, modName, axs) in rows do
    let axJson := "[" ++ String.intercalate ", " (axs.map fun a => s!"\"{jsonEscape a}\"") ++ "]"
    let leanFile := leanFileOfModule modName
    if !first then
      out := out ++ ",\n"
    first := false
    out := out ++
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
  out := out ++ "\n  ]\n}\n"
  return out

private def formatLawsMarkdown (rows : Array (ProGpuLean.Core.LawEntry.LawEntry × String × List String)) : String := Id.run do
  let mut out :=
    "# ProGPU-Lean Verified Laws Catalog\n\n" ++
    s!"> Auto-generated and kernel-audited by `formal/Audit.lean` (`Lean 4.14.0`). Total registered laws: **{rows.size}** (0 `sorry`, 0 custom axioms).\n\n" ++
    "| Subsystem | Theorem | Proof Module | Source Anchor | Axioms | Summary |\n" ++
    "|---|---|---|---|---|---|\n"
  for (law, modName, axs) in rows do
    let axStr := if axs.isEmpty then "`none` (constructive)" else String.intercalate ", " (axs.map fun a => s!"`{a}`")
    out := out ++ s!"| {law.subsystem} | `{law.theoremName}` | `{modName}` | `{law.sourceFile}:{law.sourceLines}` | {axStr} | {law.summary} |\n"
  return out

def main (args : List String) : IO UInt32 := do
  initSearchPath (← findSysroot)
  let env ← importModules #[{ module := `ProGpuLean }] {} 0
  let mut failures : Array String := #[]
  let mut auditedRows : Array (ProGpuLean.Core.LawEntry.LawEntry × String × List String) := #[]
  let mut axCache : NameMap (Array Name) := {}

  let mut seenLaws : NameSet := {}
  for law in ProGpuLean.Registry.allLaws do
    let n := parseName law.theoremName
    if seenLaws.contains n then
      failures := failures.push s!"DUPLICATE theorem registration in Registry.allLaws: {law.theoremName}"
    else
      seenLaws := seenLaws.insert n
    match env.find? n with
    | none =>
      failures := failures.push s!"MISSING theorem in environment: {law.theoremName}"
    | some (.thmInfo _) =>
      let (axs, axCache') := collectMemoAux env `ProGpuLean axCache {} n
      axCache := axCache'
      let axList := axs.toList
      let forbidden := axList.filter (fun a => !allowedAxioms.contains a)
      if !forbidden.isEmpty then
        failures := failures.push s!"FORBIDDEN AXIOMS in {law.theoremName}: {forbidden}"
      let axNames := (axList.map toString).mergeSort (· < ·)
      let modName := moduleOfDecl env n
      auditedRows := auditedRows.push (law, modName, axNames)
    | some _ =>
      failures := failures.push s!"NON-THEOREM registered in Registry.allLaws: {law.theoremName}"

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

  if args.contains "write" || args.contains "--write" then
    IO.FS.createDirAll "build"
    IO.FS.writeFile "build/laws-manifest.json" (formatManifestJson auditedRows totalEnvTheorems)
    IO.FS.writeFile "build/LAWS.md" (formatLawsMarkdown auditedRows)
    IO.println "[progpu-audit] Wrote build/laws-manifest.json and build/LAWS.md"

  IO.println s!"[progpu-audit] PASS: {auditedRows.size} registered laws audited ({totalEnvTheorems} total ProGpuLean theorems), 0 sorry, 0 forbidden axioms."
  return 0
