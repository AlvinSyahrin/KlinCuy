# KlinCuy Design System

This document is the single source of truth for visual and interaction decisions in KlinCuy (`CleanMyWindows.App`). Every page and control should follow it. When in doubt, use the stock WinUI 3 control and theme resource before inventing a custom one.

## 1. Platform and backdrop

- Framework: WinUI 3 (Windows App SDK), unpackaged, minimum Windows 10 1809 (build 17763).
- Window backdrop: **Mica Alt** via `MicaBackdrop { Kind = MicaKind.BaseAlt }`. Fall back to `DesktopAcrylicBackdrop` when `MicaController.IsSupported()` is false, then to the solid `SolidBackgroundFillColorBaseBrush`.
- Title bar: `ExtendsContentIntoTitleBar = true` with a custom title bar row (48 px tall) that holds the app icon, the app name, the **Dry-Run** toggle, and the theme picker. Keep the caption buttons area clear.
- Navigation: `NavigationView` with `PaneDisplayMode="Left"`, collapsing to `LeftCompact` below 1008 px and `LeftMinimal` below 641 px. Content pages sit on `LayerFillColorDefaultBrush` with an 8 px top-left corner radius, matching Windows 11 Settings.

## 2. Theme

- User choice: **Light**, **Dark**, or **System** (default). Stored in `%LocalAppData%\CleanMyWindows\settings.json` under `"theme"`.
- Apply by setting `RequestedTheme` on the window's root `FrameworkElement` (`ElementTheme.Light`, `ElementTheme.Dark`, `ElementTheme.Default`). Update title bar caption button colors when the theme changes.
- High Contrast: never override colors when `AccessibilitySettings.HighContrast` is true. All custom brushes must live in `ThemeDictionaries` with a `HighContrast` entry that maps to system colors (`SystemColorWindowTextColor`, `SystemColorHighlightColor`, and so on).

## 3. Color

### 3.1 Accent (Teal)

| Token | Light | Dark | Use |
| --- | --- | --- | --- |
| `CmwAccentColor` | `#0EA5A4` | `#2DD4BF` | Accent fills: primary buttons, toggles, progress, selection indicator |
| `CmwAccentTextColor` | `#0F766E` | `#2DD4BF` | Accent text and hyperlinks on page or card backgrounds |
| `CmwOnAccentTextColor` | `#042F2E` | `#042F2E` | Text and glyphs placed on an accent fill |

Override the system accent in `App.xaml` so stock controls pick it up:

```xml
<Color x:Key="SystemAccentColor">#0EA5A4</Color>            <!-- Light dictionary -->
<Color x:Key="SystemAccentColor">#2DD4BF</Color>            <!-- Dark dictionary -->
<SolidColorBrush x:Key="AccentTextFillColorPrimaryBrush" Color="#0F766E" /> <!-- Light only -->
<SolidColorBrush x:Key="TextOnAccentFillColorPrimaryBrush" Color="#042F2E" />
```

> Teal `#0EA5A4` against white is only 3.0:1, which passes for non-text UI (3:1) but fails for text. That is why light-theme text uses `#0F766E` (5.5:1 on white) and accent buttons use dark text `#042F2E` instead of white (6.9:1 on `#0EA5A4`).

### 3.2 Semantic risk colors

Risk levels map 1:1 to `CleanMyWindows.Core.Models.RiskLevel`.

| Level | Light text/icon | Dark text/icon | Light tint background | Dark tint background | Segoe Fluent glyph | Label |
| --- | --- | --- | --- | --- | --- | --- |
| Safe | `#15803D` | `#4ADE80` | `#DCFCE7` | `#14532D` at 40% | `\uE930` Completed | "Safe" / "Aman" |
| Caution | `#B45309` | `#FBBF24` | `#FEF3C7` | `#78350F` at 40% | `\uE7BA` Warning | "Caution" / "Hati-hati" |
| Critical | `#B91C1C` | `#F87171` | `#FEE2E2` | `#7F1D1D` at 40% | `\uEA39` ErrorBadge | "Critical" / "Kritis" |

Brush keys: `CmwSafeBrush`, `CmwCautionBrush`, `CmwCriticalBrush`, and `CmwSafeTintBrush`, `CmwCautionTintBrush`, `CmwCriticalTintBrush`.

**Rule: color is never the only signal.** Every risk indicator is a pill that contains the glyph *and* the text label. A `RiskBadge` user control renders this from a `RiskLevel` value so pages never hand-roll it. Screen readers get the label through `AutomationProperties.Name`, for example "Risk: Caution".

Critical items are never pre-selected in any list, and acting on them requires a `ContentDialog` confirmation that names the item.

### 3.3 Measured contrast (WCAG 2.1 AA, 4.5:1 for text)

| Foreground | Background | Ratio | Result |
| --- | --- | --- | --- |
| `#0F766E` accent text | `#FFFFFF` card | 5.5:1 | Pass |
| `#0F766E` accent text | `#F3F3F3` Mica light | 4.9:1 | Pass |
| `#042F2E` on-accent text | `#0EA5A4` accent fill | 6.9:1 | Pass |
| `#2DD4BF` accent text | `#202020` Mica dark | 8.8:1 | Pass |
| `#2DD4BF` accent text | `#2B2B2B` card dark | 7.6:1 | Pass |
| `#15803D` Safe | `#FFFFFF` | 5.0:1 | Pass |
| `#B45309` Caution | `#FFFFFF` | 5.0:1 | Pass |
| `#B91C1C` Critical | `#FFFFFF` | 6.5:1 | Pass |
| `#4ADE80` Safe | `#202020` | 9.4:1 | Pass |
| `#FBBF24` Caution | `#202020` | 9.8:1 | Pass |
| `#F87171` Critical | `#202020` | 5.9:1 | Pass |

Semantic text in light theme sits close to 4.5:1 on raw Mica (`#F3F3F3`), so place risk text on a card (`CardBackgroundFillColorDefaultBrush`) or a tint pill, never directly on the backdrop.

## 4. Typography

Use the Windows type ramp only: `CaptionTextBlockStyle` (12), `BodyTextBlockStyle` (14), `BodyStrongTextBlockStyle` (14 semibold), `SubtitleTextBlockStyle` (20), `TitleTextBlockStyle` (28). Font is Segoe UI Variable (system default). Sizes are shown with `CleanMyWindows.Core` byte formatting (for example "1.4 GB"), numbers use tabular figures where they line up in columns.

## 5. Layout and spacing

- Spacing scale: 4, 8, 12, 16, 24, 32 px. Page padding 24 px (16 px under 641 px wide).
- Cards: `CornerRadius="8"`, `Padding="16"`, background `CardBackgroundFillColorDefaultBrush`, border `CardStrokeColorDefaultBrush` 1 px.
- Each module page follows the same skeleton: header (title + one-line description), action bar (Scan, Clean, filters), summary card (item count, total size, Dry-Run notice), results list (`ListView` with checkbox, name, path, size, `RiskBadge`).
- Minimum hit target 40 x 40 px for any clickable element.

## 6. Dry-Run indicator

- When `ISafetyGuard.IsDryRun` is true, show an `InfoBar` (`Severity="Informational"`, glyph `\uE890` View) at the top of every module page: "Dry-Run is on. Nothing will be deleted or changed." / "Mode Dry-Run aktif. Tidak ada yang dihapus atau diubah."
- The primary action button reads "Simulate clean" in Dry-Run and "Clean" otherwise, so the state is visible in text, not only in the toggle.
- Results of a Dry-Run are labeled "Would free 1.2 GB", real runs "Freed 1.2 GB".

## 7. Motion

Use the built-in WinUI transitions (`EntranceThemeTransition`, `ContentThemeTransition`, connected animation on navigation). No custom animation longer than 250 ms. Respect `UISettings.AnimationsEnabled`.

## 8. Accessibility checklist

- Every interactive element is reachable by Tab and has a visible focus rectangle (default `UseSystemFocusVisuals="True"`, never disable it).
- Every icon-only button has `AutomationProperties.Name` and a `ToolTip`.
- Progress uses `ProgressBar` or `ProgressRing` with `AutomationProperties.Name` and a text status next to it.
- Long operations are cancellable with a visible **Cancel** button.
- Lists announce their count, for example "42 items, 1.2 GB".

## 9. Writing rules

- **R-01** Plain, direct language. Say what will happen: "Moves 42 files (1.2 GB) to the Recycle Bin."
- **R-02** No em dashes anywhere in UI strings, docs, or code comments. Use a period, comma, colon, or parentheses instead.
- **R-03** Sentence case for headers and buttons ("Scan now", not "Scan Now").
- **R-04** Destructive buttons name the outcome ("Move to Recycle Bin", "Disable entry"), never just "OK".
- **R-05** Bilingual strings come from `.resw` files (`Strings/en-US`, `Strings/id-ID`); no hard-coded UI text in XAML.
