import ProGpuLean.Core.Models.FontsHintingColorAndSubsetting

/-!
  # ProGpuLean.Src.ProGPUNative.Text.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Text.Root
open ProGpuLean.Core.Models.FontsHintingColorAndSubsetting

theorem avar_clamp_idempotent (v : Int) :
    clampF2Dot14 (clampF2Dot14 v) = clampF2Dot14 v := by
  unfold clampF2Dot14 F2DOT14_MIN F2DOT14_MAX
  omega

/-- Single-axis `gvar` tent-weight zero condition:
    when an axis is omitted from caller coordinates, its normalized value is `0`;
    if the tuple's `peak ≠ 0` and `start` and `end` do not strictly straddle `0` (standard
    non-zero peak where `0` is outside `(start, end)`), the axis weight is `0`, zeroing
    the tuple scalar! (Fixes C++ `progpu_native_gvar_tuples.cpp:131` skipping omitted axes.) -/
def gvarAxisWeightZero (coord peak axisStart axisEnd : Int) : Bool :=
  (peak > 0 && (coord ≤ axisStart || coord ≥ axisEnd)) ||
  (peak < 0 && (coord ≤ axisStart || coord ≥ axisEnd))

theorem gvar_omitted_axis_zeroes_positive_peak (peak axisStart axisEnd : Int)
    (hp : peak > 0) (hs : 0 ≤ axisStart) :
    gvarAxisWeightZero 0 peak axisStart axisEnd = true := by
  unfold gvarAxisWeightZero
  simp [hp, hs]

def CPAL_FOREGROUND_SENTINEL : Nat := 65535 -- 0xFFFF

def SBIX_MAX_DUPE_DEPTH      : Nat := 16

def GLYF_MAX_COMPOSITE_DEPTH : Nat := 32

def SVG_MAX_REFERENCE_DEPTH  : Nat := 64

/-- Foreground sentinel `0xFFFF` is strictly distinct from any palette entry index `< numEntries`
    whenever `numEntries ≤ 65535`. -/
theorem cpal_foreground_distinct (entryIdx numEntries : Nat)
    (hlt : entryIdx < numEntries) (hcap : numEntries ≤ CPAL_FOREGROUND_SENTINEL) :
    entryIdx ≠ CPAL_FOREGROUND_SENTINEL := by
  unfold CPAL_FOREGROUND_SENTINEL at *
  omega

/-- UTF-16 surrogate pair encoding of an astral scalar `cp ∈ [0x10000, 0x10FFFF]`. -/
def utf16HighSurrogate (cp : Nat) : Nat := 55296 + (cp - 65536) / 1024

def utf16LowSurrogate  (cp : Nat) : Nat := 56320 + (cp - 65536) % 1024

def utf16DecodeSurrogate (hi lo : Nat) : Nat := 65536 + (hi - 55296) * 1024 + (lo - 56320)

/-- **UTF-16 Astral Surrogate Bijection Theorem**:
    For every astral Unicode scalar `0x10000 ≤ cp ≤ 0x10FFFF`, `utf16HighSurrogate` lies in
    `[0xD800, 0xDBFF]`, `utf16LowSurrogate` lies in `[0xDC00, 0xDFFF]`, and decoding recovers
    `cp` exactly. -/
theorem utf16_surrogate_roundtrip (cp : Nat) (hlo : 65536 ≤ cp) (hhi : cp ≤ 1114111) :
    let hi := utf16HighSurrogate cp
    let lo := utf16LowSurrogate cp
    55296 ≤ hi ∧ hi ≤ 56319 ∧ 56320 ≤ lo ∧ lo ≤ 57343 ∧ utf16DecodeSurrogate hi lo = cp := by
  unfold utf16HighSurrogate utf16LowSurrogate utf16DecodeSurrogate
  omega

end ProGpuLean.Src.ProGPUNative.Text.Root
