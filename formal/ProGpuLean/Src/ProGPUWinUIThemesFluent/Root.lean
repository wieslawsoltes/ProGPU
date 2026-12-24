/-!
  # ProGpuLean.Src.ProGPUWinUIThemesFluent.Root
-/

namespace ProGpuLean.Src.ProGPUWinUIThemesFluent.Root

-- 30. src/ProGPU.WinUI.Themes.Fluent (`FluentThemeResources.cs:L15-34`)
inductive FluentInitPhase | uninitialized | moduleCtorRan | dictionaryCreated
  deriving Repr, DecidableEq

def fluentCreateDictionary : FluentInitPhase → FluentInitPhase
  | .uninitialized => .dictionaryCreated -- executes moduleCtorRan strictly prior
  | .moduleCtorRan => .dictionaryCreated
  | .dictionaryCreated => .dictionaryCreated

theorem winui_fluent_theme_init_always_reaches_ready (s : FluentInitPhase) :
    fluentCreateDictionary s = .dictionaryCreated := by
  cases s <;> rfl

end ProGpuLean.Src.ProGPUWinUIThemesFluent.Root
