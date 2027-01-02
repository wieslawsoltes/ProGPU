//! Original ordered family preferences; these names are not provider capabilities.
use super::{FontPlatform, name_key};
use std::collections::HashSet;
const AR: &[&str] = &[
    "Geeza Pro",
    "Noto Naskh Arabic",
    "Noto Sans Arabic",
    "Segoe UI",
    "Traditional Arabic",
    "Arabic Typesetting",
    "Tahoma",
    "Arial",
    "DejaVu Sans",
];
const JA: &[&str] = &[
    "Hiragino Sans",
    "Hiragino Kaku Gothic ProN",
    "Yu Gothic",
    "Meiryo",
    "Noto Sans CJK JP",
    "Noto Sans JP",
    ".Aqua Kana",
];
const KO: &[&str] = &[
    "Apple SD Gothic Neo",
    "AppleGothic",
    "Malgun Gothic",
    "Noto Sans CJK KR",
    "Noto Sans KR",
];
const ZH_HANT: &[&str] = &[
    "PingFang TC",
    "Heiti TC",
    "Noto Sans CJK TC",
    "Noto Sans TC",
    "Microsoft JhengHei",
    "Songti TC",
];
const ZH_HANS: &[&str] = &[
    "PingFang SC",
    "Hiragino Sans GB",
    "Heiti SC",
    "Noto Sans CJK SC",
    "Noto Sans SC",
    "Microsoft YaHei",
    "SimHei",
    "Songti SC",
    "Noto Sans CJK JP",
    "Noto Sans JP",
];
fn language(tag: &str) -> &'static [&'static str] {
    let tag = tag.trim().replace('_', "-").to_lowercase();
    match tag.split('-').next().unwrap_or("") {
        "ar" => AR,
        "ja" => JA,
        "ko" => KO,
        "zh" if tag.contains("-hant")
            || ["-tw", "-hk", "-mo"]
                .iter()
                .any(|suffix| tag.ends_with(suffix)) =>
        {
            ZH_HANT
        }
        "zh" => ZH_HANS,
        _ => &[],
    }
}
/// Language preferences precede the original single scalar-range family branch.
pub fn fallback_family_preferences(
    language_tags: Option<&[&str]>,
    codepoint: i32,
) -> Vec<&'static str> {
    let mut output = Vec::new();
    let mut seen = HashSet::new();
    let mut add = |values: &'static [&'static str]| {
        for &name in values {
            if seen.insert(name_key(name)) {
                output.push(name);
            }
        }
    };
    for tag in language_tags.unwrap_or(&[]) {
        add(language(tag));
    }
    match codepoint {
        0x0600..=0x06ff
        | 0x0750..=0x077f
        | 0x0870..=0x089f
        | 0x08a0..=0x08ff
        | 0xfb50..=0xfdff
        | 0xfe70..=0xfeff
        | 0x1ee00..=0x1eeff => add(AR),
        0x0590..=0x05ff | 0xfb1d..=0xfb4f => add(&[
            "Arial Hebrew",
            "Lucida Grande",
            "Noto Sans Hebrew",
            "Segoe UI",
            "Arial",
            "DejaVu Sans",
        ]),
        0x1f000..=0x1faff => add(&[
            "Apple Color Emoji",
            "Segoe UI Emoji",
            "Noto Color Emoji",
            "Noto Emoji",
            "Segoe UI Symbol",
        ]),
        0x2000..=0x2bff => add(&[
            "Apple Symbols",
            "Zapf Dingbats",
            "Segoe UI Symbol",
            "Noto Sans Symbols 2",
            "Noto Sans Symbols",
            "Apple Color Emoji",
            "Segoe UI Emoji",
            "Noto Color Emoji",
            "Symbola",
            "DejaVu Sans",
        ]),
        0x3040..=0x30ff => add(JA),
        0xac00..=0xd7af | 0x1100..=0x11ff => add(KO),
        0x3400..=0x9fff | 0xf900..=0xfaff | 0x20000..=0x323af => add(ZH_HANS),
        0x0020..=0x024f | 0x0370..=0x052f | 0x1e00..=0x1fff | 0x2de0..=0x2dff | 0xa640..=0xa69f => {
            add(&[
                "Helvetica",
                "Arial",
                "Segoe UI",
                "Noto Sans",
                "DejaVu Sans",
                "Liberation Sans",
            ])
        }
        _ => {}
    }
    output
}
fn strip_family_quotes_and_space(name: &str) -> &str {
    let mut text = name.trim_matches(|ch: char| ch.is_ascii_whitespace());
    while text.len() >= 2 {
        let bytes = text.as_bytes();
        let first = bytes[0];
        let last = bytes[bytes.len() - 1];
        if (first == b'\'' && last == b'\'') || (first == b'"' && last == b'"') {
            text = text[1..text.len() - 1].trim_matches(|ch: char| ch.is_ascii_whitespace());
        } else {
            break;
        }
    }
    text
}

/// Generic family with an ordered platform-specific preference list.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum GenericFontFamily {
    /// Generic sans-serif family.
    SansSerif,
    /// Generic serif family.
    Serif,
    /// Generic monospace family.
    Monospace,
}
impl GenericFontFamily {
    /// Parse supported generic family names and UI aliases, ignoring case, outer whitespace,
    /// and matching single or double quotes.
    pub fn parse(name: &str) -> Option<Self> {
        match strip_family_quotes_and_space(name)
            .to_ascii_lowercase()
            .as_str()
        {
            "sans-serif" | "system-ui" | "ui-sans-serif" | "-apple-system"
            | "blinkmacsystemfont" => Some(Self::SansSerif),
            "serif" | "ui-serif" => Some(Self::Serif),
            "monospace" | "ui-monospace" => Some(Self::Monospace),
            _ => None,
        }
    }
    /// Ordered catalog family names for the selected platform and generic family.
    pub fn preferences(self, platform: FontPlatform) -> &'static [&'static str] {
        match (platform, self) {
            (FontPlatform::MacOs, Self::SansSerif) => &["Helvetica", "Arial"],
            (FontPlatform::MacOs, Self::Serif) => &["Times", "Times New Roman"],
            (FontPlatform::MacOs, Self::Monospace) => &["Menlo", "Monaco", "Courier"],
            (FontPlatform::Windows, Self::SansSerif) => &["Segoe UI", "Arial"],
            (FontPlatform::Windows, Self::Serif) => &["Times New Roman", "Georgia"],
            (FontPlatform::Windows, Self::Monospace) => &["Consolas", "Courier New"],
            (_, Self::SansSerif) => &["Noto Sans", "DejaVu Sans", "Liberation Sans", "Arial"],
            (_, Self::Serif) => &["Noto Serif", "DejaVu Serif", "Liberation Serif"],
            (_, Self::Monospace) => &["Noto Sans Mono", "DejaVu Sans Mono", "Liberation Mono"],
        }
    }
    /// Cross-platform CSS/UI generic and named family alias chains consulted when an exact
    /// installed family match is absent. Matches `ProGPU.Native`'s system font catalog policy.
    pub fn alias_preferences(family: &str, platform: FontPlatform) -> &'static [&'static str] {
        const APPLE_SANS: &[&str] = &[
            "SF Pro",
            "SF Pro Text",
            "SF Pro Display",
            ".SF NS",
            ".SFNS-Regular",
            ".SFUI-Regular",
            ".SF UI Text",
            ".SF UI Display",
            "Helvetica Neue",
            "Helvetica",
            "Arial",
            "Inter",
            "DejaVu Sans",
            "Liberation Sans",
            "Noto Sans",
        ];
        const APPLE_SERIF: &[&str] = &[
            "New York",
            "Times New Roman",
            "Georgia",
            "Times",
            "DejaVu Serif",
            "Liberation Serif",
            "Noto Serif",
        ];
        const APPLE_MONO: &[&str] = &[
            "SF Mono",
            "Menlo",
            "Monaco",
            "Courier New",
            "Courier",
            "DejaVu Sans Mono",
            "Liberation Mono",
            "Noto Sans Mono",
            "JetBrains Mono",
        ];
        const APPLE_CURSIVE: &[&str] = &[
            "Apple Chancery",
            "Snell Roundhand",
            "Bradley Hand",
            "Marker Felt",
            "Comic Sans MS",
            "DejaVu Serif",
            "Liberation Serif",
        ];
        const APPLE_FANTASY: &[&str] = &[
            "Papyrus",
            "Copperplate",
            "Impact",
            "Helvetica Neue",
            "DejaVu Sans",
        ];
        const APPLE_EMOJI: &[&str] = &[
            "Apple Color Emoji",
            "Noto Color Emoji",
            "Noto Emoji",
            "Segoe UI Emoji",
        ];
        const APPLE_ROUNDED: &[&str] = &[
            "SF Pro Rounded",
            "SF Pro",
            "Helvetica Neue",
            "Inter",
            "DejaVu Sans",
        ];

        const WINDOWS_SANS: &[&str] = &[
            "Segoe UI",
            "Segoe UI Variable",
            "Arial",
            "Tahoma",
            "Calibri",
            "Inter",
            "DejaVu Sans",
            "Liberation Sans",
            "Noto Sans",
        ];
        const WINDOWS_SERIF: &[&str] = &[
            "Georgia",
            "Times New Roman",
            "Cambria",
            "Constantia",
            "DejaVu Serif",
            "Liberation Serif",
            "Noto Serif",
        ];
        const WINDOWS_MONO: &[&str] = &[
            "Cascadia Mono",
            "Cascadia Code",
            "Consolas",
            "Courier New",
            "Lucida Console",
            "DejaVu Sans Mono",
            "Liberation Mono",
            "Noto Sans Mono",
            "JetBrains Mono",
        ];
        const WINDOWS_CURSIVE: &[&str] = &[
            "Segoe Script",
            "Segoe Print",
            "Comic Sans MS",
            "Gabriola",
            "Georgia",
            "DejaVu Serif",
        ];
        const WINDOWS_FANTASY: &[&str] = &[
            "Impact",
            "Copperplate Gothic Bold",
            "Copperplate Gothic",
            "Papyrus",
            "Segoe UI",
            "DejaVu Sans",
        ];
        const WINDOWS_EMOJI: &[&str] = &[
            "Segoe UI Emoji",
            "Segoe UI Symbol",
            "Noto Color Emoji",
            "Noto Emoji",
        ];
        const WINDOWS_ROUNDED: &[&str] = &[
            "Nunito",
            "Quicksand",
            "Inter",
            "Segoe UI",
            "DejaVu Sans",
            "Liberation Sans",
            "Noto Sans",
        ];

        const LINUX_SANS: &[&str] = &[
            "DejaVu Sans",
            "Liberation Sans",
            "Noto Sans",
            "Ubuntu",
            "Inter",
            "Cantarell",
            "Roboto",
            "Helvetica Neue",
            "Helvetica",
            "Arial",
            "Segoe UI",
            "SF Pro",
        ];
        const LINUX_SERIF: &[&str] = &[
            "DejaVu Serif",
            "Liberation Serif",
            "Noto Serif",
            "FreeSerif",
            "Georgia",
            "Times New Roman",
            "Cambria",
            "New York",
        ];
        const LINUX_MONO: &[&str] = &[
            "DejaVu Sans Mono",
            "Liberation Mono",
            "Noto Sans Mono",
            "JetBrains Mono",
            "Ubuntu Mono",
            "Fira Code",
            "Cascadia Mono",
            "Consolas",
            "Menlo",
            "SF Mono",
            "Courier New",
        ];
        const LINUX_CURSIVE: &[&str] = &[
            "Z003",
            "URW Chancery L",
            "Comic Sans MS",
            "Segoe Script",
            "Apple Chancery",
            "Dancing Script",
            "DejaVu Serif",
            "Liberation Serif",
            "Noto Serif",
        ];
        const LINUX_FANTASY: &[&str] = &[
            "Impact",
            "URW Bookman",
            "C059",
            "Papyrus",
            "Copperplate",
            "DejaVu Sans",
            "Liberation Sans",
            "Noto Sans",
        ];
        const LINUX_EMOJI: &[&str] = &[
            "Noto Color Emoji",
            "Noto Emoji",
            "Twemoji",
            "EmojiOne Color",
            "Symbola",
            "Apple Color Emoji",
            "Segoe UI Emoji",
            "DejaVu Sans",
        ];
        const LINUX_ROUNDED: &[&str] = &[
            "SF Pro Rounded",
            "Nunito",
            "Quicksand",
            "Inter",
            "DejaVu Sans",
            "Liberation Sans",
            "Noto Sans",
            "Segoe UI",
        ];

        const ALIAS_HELVETICA_NEUE: &[&str] = &[
            "Helvetica",
            "Arial",
            "Liberation Sans",
            "DejaVu Sans",
            "Noto Sans",
            "Inter",
            "SF Pro",
            "Segoe UI",
            "Roboto",
        ];
        const ALIAS_HELVETICA: &[&str] = &[
            "Helvetica Neue",
            "Arial",
            "Liberation Sans",
            "DejaVu Sans",
            "Noto Sans",
            "Inter",
            "SF Pro",
            "Segoe UI",
            "Roboto",
        ];
        const ALIAS_ARIAL: &[&str] = &[
            "Liberation Sans",
            "Helvetica Neue",
            "Helvetica",
            "DejaVu Sans",
            "Noto Sans",
            "Inter",
            "Segoe UI",
            "SF Pro",
            "Roboto",
        ];
        const ALIAS_DEJAVU_SANS: &[&str] = &[
            "Liberation Sans",
            "Noto Sans",
            "Inter",
            "Ubuntu",
            "Segoe UI",
            "SF Pro",
            "Helvetica Neue",
            "Arial",
            "Roboto",
        ];
        const ALIAS_LIBERATION_SANS: &[&str] = &[
            "DejaVu Sans",
            "Arial",
            "Noto Sans",
            "Inter",
            "Helvetica Neue",
            "Helvetica",
            "Segoe UI",
            "SF Pro",
            "Roboto",
        ];
        const ALIAS_NOTO_SANS: &[&str] = &[
            "DejaVu Sans",
            "Liberation Sans",
            "Inter",
            "Roboto",
            "Segoe UI",
            "SF Pro",
            "Helvetica Neue",
            "Arial",
        ];
        const ALIAS_ROBOTO: &[&str] = &[
            "Noto Sans",
            "Inter",
            "DejaVu Sans",
            "Liberation Sans",
            "Segoe UI",
            "SF Pro",
            "Helvetica Neue",
            "Arial",
        ];
        const ALIAS_CASCADIA_MONO: &[&str] = &[
            "Consolas",
            "Menlo",
            "SF Mono",
            "JetBrains Mono",
            "DejaVu Sans Mono",
            "Liberation Mono",
            "Noto Sans Mono",
            "Courier New",
        ];
        const ALIAS_DEJAVU_SANS_MONO: &[&str] = &[
            "Liberation Mono",
            "Noto Sans Mono",
            "JetBrains Mono",
            "Consolas",
            "Menlo",
            "SF Mono",
            "Cascadia Mono",
            "Courier New",
        ];
        const ALIAS_LIBERATION_MONO: &[&str] = &[
            "DejaVu Sans Mono",
            "Courier New",
            "Noto Sans Mono",
            "Consolas",
            "Menlo",
            "SF Mono",
            "JetBrains Mono",
            "Cascadia Mono",
        ];
        const ALIAS_COURIER: &[&str] = &[
            "Courier New",
            "Courier",
            "Liberation Mono",
            "DejaVu Sans Mono",
            "Noto Sans Mono",
            "Consolas",
            "Menlo",
            "SF Mono",
        ];
        const ALIAS_TIMES_NEW_ROMAN: &[&str] = &[
            "Times New Roman",
            "Times",
            "Liberation Serif",
            "DejaVu Serif",
            "Noto Serif",
            "Georgia",
            "New York",
            "Cambria",
        ];
        const ALIAS_LIBERATION_SERIF: &[&str] = &[
            "Times New Roman",
            "DejaVu Serif",
            "Noto Serif",
            "Georgia",
            "New York",
            "Cambria",
        ];
        const ALIAS_DEJAVU_SERIF: &[&str] = &[
            "Liberation Serif",
            "Times New Roman",
            "Noto Serif",
            "Georgia",
            "New York",
            "Cambria",
        ];
        const ALIAS_OTHER_SERIF: &[&str] = &[
            "Georgia",
            "Times New Roman",
            "New York",
            "Cambria",
            "Liberation Serif",
            "DejaVu Serif",
            "Noto Serif",
        ];

        struct PlatformAliasChains {
            generic_sans: &'static [&'static str],
            generic_serif: &'static [&'static str],
            generic_mono: &'static [&'static str],
            generic_cursive: &'static [&'static str],
            generic_fantasy: &'static [&'static str],
            generic_emoji: &'static [&'static str],
            generic_rounded: &'static [&'static str],
            alias_segoe_ui: &'static [&'static str],
            alias_sf_pro: &'static [&'static str],
            alias_inter: &'static [&'static str],
            alias_consolas: &'static [&'static str],
            alias_menlo: &'static [&'static str],
        }

        let chains = match platform {
            FontPlatform::MacOs => PlatformAliasChains {
                generic_sans: APPLE_SANS,
                generic_serif: APPLE_SERIF,
                generic_mono: APPLE_MONO,
                generic_cursive: APPLE_CURSIVE,
                generic_fantasy: APPLE_FANTASY,
                generic_emoji: APPLE_EMOJI,
                generic_rounded: APPLE_ROUNDED,
                alias_segoe_ui: &[
                    "SF Pro",
                    "SF Pro Text",
                    "Helvetica Neue",
                    "Inter",
                    "DejaVu Sans",
                    "Liberation Sans",
                    "Helvetica",
                    "Arial",
                    "Noto Sans",
                    "Roboto",
                ],
                alias_sf_pro: &[
                    "SF Pro",
                    "SF Pro Text",
                    "SF Pro Display",
                    ".SF NS",
                    ".SFNS-Regular",
                    ".SFUI-Regular",
                    ".SF UI Text",
                    ".SF UI Display",
                    "Helvetica Neue",
                    "Inter",
                    "Segoe UI",
                    "DejaVu Sans",
                    "Liberation Sans",
                    "Helvetica",
                    "Arial",
                ],
                alias_inter: &[
                    "SF Pro",
                    "SF Pro Text",
                    "Helvetica Neue",
                    "Segoe UI",
                    "DejaVu Sans",
                    "Liberation Sans",
                    "Noto Sans",
                    "Helvetica",
                    "Arial",
                ],
                alias_consolas: &[
                    "Menlo",
                    "SF Mono",
                    "Monaco",
                    "DejaVu Sans Mono",
                    "Liberation Mono",
                    "Noto Sans Mono",
                    "JetBrains Mono",
                    "Cascadia Mono",
                    "Courier New",
                ],
                alias_menlo: &[
                    "SF Mono",
                    "Menlo",
                    "Monaco",
                    "Consolas",
                    "DejaVu Sans Mono",
                    "Liberation Mono",
                    "Noto Sans Mono",
                    "JetBrains Mono",
                    "Courier New",
                ],
            },
            FontPlatform::Windows => PlatformAliasChains {
                generic_sans: WINDOWS_SANS,
                generic_serif: WINDOWS_SERIF,
                generic_mono: WINDOWS_MONO,
                generic_cursive: WINDOWS_CURSIVE,
                generic_fantasy: WINDOWS_FANTASY,
                generic_emoji: WINDOWS_EMOJI,
                generic_rounded: WINDOWS_ROUNDED,
                alias_segoe_ui: &[
                    "Segoe UI",
                    "Inter",
                    "Arial",
                    "Tahoma",
                    "DejaVu Sans",
                    "Liberation Sans",
                    "SF Pro",
                    "Helvetica Neue",
                    "Noto Sans",
                ],
                alias_sf_pro: &[
                    "Segoe UI",
                    "Inter",
                    "Helvetica Neue",
                    "Arial",
                    "DejaVu Sans",
                    "Liberation Sans",
                    "Noto Sans",
                    "Helvetica",
                ],
                alias_inter: &[
                    "Segoe UI",
                    "Arial",
                    "Tahoma",
                    "DejaVu Sans",
                    "Liberation Sans",
                    "SF Pro",
                    "Helvetica Neue",
                    "Noto Sans",
                ],
                alias_consolas: &[
                    "Cascadia Mono",
                    "Courier New",
                    "Lucida Console",
                    "Menlo",
                    "DejaVu Sans Mono",
                    "Liberation Mono",
                    "Noto Sans Mono",
                    "JetBrains Mono",
                ],
                alias_menlo: &[
                    "Consolas",
                    "Cascadia Mono",
                    "Courier New",
                    "SF Mono",
                    "Monaco",
                    "DejaVu Sans Mono",
                    "Liberation Mono",
                    "Noto Sans Mono",
                    "JetBrains Mono",
                ],
            },
            FontPlatform::Linux | FontPlatform::Browser | FontPlatform::Other => {
                PlatformAliasChains {
                    generic_sans: LINUX_SANS,
                    generic_serif: LINUX_SERIF,
                    generic_mono: LINUX_MONO,
                    generic_cursive: LINUX_CURSIVE,
                    generic_fantasy: LINUX_FANTASY,
                    generic_emoji: LINUX_EMOJI,
                    generic_rounded: LINUX_ROUNDED,
                    alias_segoe_ui: &[
                        "Inter",
                        "DejaVu Sans",
                        "Liberation Sans",
                        "SF Pro",
                        "Helvetica Neue",
                        "Noto Sans",
                        "Ubuntu",
                        "Roboto",
                        "Helvetica",
                        "Arial",
                    ],
                    alias_sf_pro: &[
                        "Helvetica Neue",
                        "Inter",
                        "Segoe UI",
                        "DejaVu Sans",
                        "Liberation Sans",
                        "Noto Sans",
                        "Ubuntu",
                        "Helvetica",
                        "Arial",
                        "Roboto",
                    ],
                    alias_inter: &[
                        "DejaVu Sans",
                        "Liberation Sans",
                        "Noto Sans",
                        "Ubuntu",
                        "Segoe UI",
                        "SF Pro",
                        "Helvetica Neue",
                        "Roboto",
                        "Arial",
                    ],
                    alias_consolas: &[
                        "Menlo",
                        "DejaVu Sans Mono",
                        "Liberation Mono",
                        "Noto Sans Mono",
                        "JetBrains Mono",
                        "Cascadia Mono",
                        "SF Mono",
                        "Monaco",
                        "Courier New",
                    ],
                    alias_menlo: &[
                        "Consolas",
                        "DejaVu Sans Mono",
                        "Liberation Mono",
                        "Noto Sans Mono",
                        "JetBrains Mono",
                        "SF Mono",
                        "Monaco",
                        "Cascadia Mono",
                        "Courier New",
                    ],
                }
            }
        };

        let normalized = strip_family_quotes_and_space(family).to_ascii_lowercase();
        match normalized.as_str() {
            "sans-serif" | "system-ui" | "ui-sans-serif" | "-apple-system"
            | "blinkmacsystemfont" | "tahoma" | "verdana" | "ubuntu" | "cantarell" => {
                chains.generic_sans
            }
            "serif" | "ui-serif" => chains.generic_serif,
            "monospace" | "ui-monospace" | "jetbrains mono" | "fira code" | "ubuntu mono"
            | "droid sans mono" | "roboto mono" | "lucida console" => chains.generic_mono,
            "cursive" => chains.generic_cursive,
            "fantasy" => chains.generic_fantasy,
            "emoji" | "apple color emoji" | "segoe ui emoji" | "noto color emoji"
            | "noto emoji" => chains.generic_emoji,
            "ui-rounded" => chains.generic_rounded,
            "segoe ui" | "segoe ui variable" => chains.alias_segoe_ui,
            "sf pro" | "sf pro text" | "sf pro display" | ".applesystemuifont" | ".sf ns"
            | ".sfns-regular" | ".sfui-regular" | ".sf ui text" | ".sf ui display" => {
                chains.alias_sf_pro
            }
            "inter" => chains.alias_inter,
            "helvetica neue" => ALIAS_HELVETICA_NEUE,
            "helvetica" => ALIAS_HELVETICA,
            "arial" => ALIAS_ARIAL,
            "dejavu sans" => ALIAS_DEJAVU_SANS,
            "liberation sans" => ALIAS_LIBERATION_SANS,
            "noto sans" => ALIAS_NOTO_SANS,
            "roboto" => ALIAS_ROBOTO,
            "consolas" => chains.alias_consolas,
            "menlo" | "sf mono" | "monaco" => chains.alias_menlo,
            "cascadia mono" | "cascadia code" => ALIAS_CASCADIA_MONO,
            "dejavu sans mono" => ALIAS_DEJAVU_SANS_MONO,
            "liberation mono" => ALIAS_LIBERATION_MONO,
            "courier new" | "courier" => ALIAS_COURIER,
            "times new roman" | "times" => ALIAS_TIMES_NEW_ROMAN,
            "liberation serif" => ALIAS_LIBERATION_SERIF,
            "dejavu serif" => ALIAS_DEJAVU_SERIF,
            "noto serif" | "georgia" | "new york" | "cambria" | "garamond" | "palatino" => {
                ALIAS_OTHER_SERIF
            }
            _ => &[],
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn generic_parse_handles_quotes_whitespace_and_apple_system() {
        assert_eq!(
            GenericFontFamily::parse("  'sans-serif'  "),
            Some(GenericFontFamily::SansSerif)
        );
        assert_eq!(
            GenericFontFamily::parse("\"-apple-system\""),
            Some(GenericFontFamily::SansSerif)
        );
        assert_eq!(
            GenericFontFamily::parse(" BlinkMacSystemFont "),
            Some(GenericFontFamily::SansSerif)
        );
        assert_eq!(
            GenericFontFamily::parse("\"UI-MONOSPACE\""),
            Some(GenericFontFamily::Monospace)
        );
        assert_eq!(GenericFontFamily::parse("'serif\""), None);
    }

    #[test]
    fn cross_platform_alias_chains_cover_new_aliases_and_quotes() {
        assert_eq!(
            GenericFontFamily::alias_preferences("  \"Segoe UI\"  ", FontPlatform::Linux)
                .first()
                .copied(),
            Some("Inter")
        );
        assert_eq!(
            GenericFontFamily::alias_preferences("'-apple-system'", FontPlatform::Linux),
            GenericFontFamily::alias_preferences("sans-serif", FontPlatform::Linux)
        );
        assert_eq!(
            GenericFontFamily::alias_preferences("BlinkMacSystemFont", FontPlatform::MacOs),
            GenericFontFamily::alias_preferences("system-ui", FontPlatform::MacOs)
        );
        let apple_sans = GenericFontFamily::alias_preferences("sans-serif", FontPlatform::MacOs);
        assert!(apple_sans.contains(&".SFUI-Regular"));
        assert!(apple_sans.contains(&".SF UI Text"));
        assert!(apple_sans.contains(&".SF UI Display"));

        for sans_alias in ["tahoma", "verdana", "ubuntu", "cantarell"] {
            assert!(
                !GenericFontFamily::alias_preferences(sans_alias, FontPlatform::Linux).is_empty(),
                "expected sans alias for {sans_alias}"
            );
        }
        for serif_alias in ["garamond", "palatino"] {
            assert!(
                GenericFontFamily::alias_preferences(serif_alias, FontPlatform::Linux)
                    .contains(&"Liberation Serif"),
                "expected serif alias for {serif_alias}"
            );
        }
        for mono_alias in [
            "jetbrains mono",
            "fira code",
            "ubuntu mono",
            "droid sans mono",
            "roboto mono",
            "lucida console",
        ] {
            assert!(
                GenericFontFamily::alias_preferences(mono_alias, FontPlatform::Linux)
                    .contains(&"Liberation Mono"),
                "expected mono alias for {mono_alias}"
            );
        }
        for emoji_alias in [
            "apple color emoji",
            "segoe ui emoji",
            "noto color emoji",
            "noto emoji",
        ] {
            assert!(
                GenericFontFamily::alias_preferences(emoji_alias, FontPlatform::Linux)
                    .contains(&"Noto Color Emoji"),
                "expected emoji alias for {emoji_alias}"
            );
        }
        assert!(
            GenericFontFamily::alias_preferences("NonexistentCustomFamilyXYZ", FontPlatform::Linux)
                .is_empty()
        );
    }
}
