# FlashMeasure External Language Packs (`locales/`)

FlashMeasure uses a commercial external-JSON localization architecture shared by both `FlashMeasure.Core` (HTML/Excel/XPS reports, verdicts, dynamic formatters) and `FlashMeasure.App` (WPF UI, menus, dialogs).

## Adding a New Language (Zero Recompilation Required)

1. Copy `locales/en-US.json` to `locales/<BCP47-code>.json` (e.g. `locales/ja-JP.json`, `locales/de-DE.json`, `locales/ko-KR.json`).
2. Update the header metadata:
   - `"code"`: e.g. `"ja-JP"`
   - `"displayName"`: e.g. `"日本語 (JA)"`
   - `"shortBadge"`: e.g. `"日本語"`
   - `"isDefault"`: `false`
3. Translate all values in `"strings"`, `"uiMap"`, and `"fragments"` while preserving every `{0}`, `{1}` format placeholder.
4. Place the file into the application's `locales/` directory — the new language automatically appears in **Menu → Language** and **Options → Display & Language → UI Language**.

## Developer & CI Validation Gates

1. **Fast static pack check** (JSON schema, 100% key parity vs `zh-CN.json`, `{0}/{1}` placeholder parity, CJK leak check, XAML source scan):
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/check-i18n.ps1 -ScanSource
   ```
2. **Full live WPF multi-window CJK leak + hot-drop CI gate**:
   ```powershell
   artifacts\Release\FlashMeasure.exe --verify-i18n
   ```

## Authoring Rules for New Features

- Prefer semantic keys in `locales/zh-CN.json` + `locales/en-US.json` via:
  - **XAML**: `Content="{local:Loc btn.measure}"` (live-updates on language change!)
  - **C# (App)**: `UiStrings.T("key")` / `UiStrings.F("key", arg0)`
  - **C# (Core)**: `LocalizationManager.T("key", lang)` / `LocalizationManager.FFor(lang, "key", arg0)`
  - **Dialogs**: `UiDialog.Show(this, msg, title)` instead of raw `MessageBox.Show(...)`
- Avoid fixed narrow `Width` on text labels/ComboBoxes (allow room for 1.5×–2.0× English/German text expansion).
