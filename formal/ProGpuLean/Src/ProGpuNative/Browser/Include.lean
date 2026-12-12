/-!
  # ProGpuLean.Src.ProGpuNative.Browser.Include
-/

namespace ProGpuLean.NativeBrowser.Include

inductive HeaderTarget | includeNext | emscriptenWebgpu deriving DecidableEq, Repr

def dispatchWebgpuHeader (isBridge : Bool) : HeaderTarget :=
  if isBridge then .includeNext else .emscriptenWebgpu

theorem browser_webgpu_header_dispatch_total_exclusive (isBridge : Bool) :
    (dispatchWebgpuHeader isBridge = .includeNext ↔ isBridge = true) ∧
    (dispatchWebgpuHeader isBridge = .emscriptenWebgpu ↔ isBridge = false) := by
  cases isBridge <;> decide

end ProGpuLean.NativeBrowser.Include
