/-!
  # ProGpuLean.Core.LawEntry

  Shared verified-law registry record.
-/

namespace ProGpuLean.Core.LawEntry

structure LawEntry where
  theoremName : String
  subsystem   : String
  sourceFile  : String
  sourceLines : String
  summary     : String
  deriving Repr, DecidableEq

end ProGpuLean.Core.LawEntry
