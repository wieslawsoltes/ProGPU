/-!
  # ProGpuLean.Src.ProGPUBackend.Native
-/

namespace ProGpuLean.Src.ProGPUBackend.Native

def staticResolverStub (_symbol : String) : Option Nat := none

theorem browser_static_resolver_stub_always_null (sym : String) :
    staticResolverStub sym = none := rfl

end ProGpuLean.Src.ProGPUBackend.Native
