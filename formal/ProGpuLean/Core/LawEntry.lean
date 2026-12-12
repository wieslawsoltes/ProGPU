/-!
  # ProGpuLean.Core.LawEntry

  Shared verified-law registry record.
-/

namespace ProGpuLean

structure LawEntry where
  theoremName : String
  subsystem   : String
  sourceFile  : String
  sourceLines : String
  summary     : String
  deriving Repr, DecidableEq

end ProGpuLean
