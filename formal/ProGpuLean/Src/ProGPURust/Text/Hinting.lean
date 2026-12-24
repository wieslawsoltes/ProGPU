/-!
  # ProGpuLean.Src.ProGPURust.Text.Hinting
-/

namespace ProGpuLean.Src.ProGPURust.Text.Hinting

def HINT_CACHE_CAP : Nat := 16

theorem hinted_font_cache_fifo_cursor_and_cap16 (cursor live : Nat) (occupied : Bool)
    (hlive : live ≤ HINT_CACHE_CAP) (hocc : occupied = false → live < HINT_CACHE_CAP) :
    (cursor + 1) % HINT_CACHE_CAP < HINT_CACHE_CAP ∧
    (if occupied then live else live + 1) ≤ HINT_CACHE_CAP := by
  simp only [HINT_CACHE_CAP] at *
  cases occupied <;> simp_all <;> omega

end ProGpuLean.Src.ProGPURust.Text.Hinting
