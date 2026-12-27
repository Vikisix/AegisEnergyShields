# Translation & Localization Guide

Community translations are welcome! All player-visible text in **Aegis Energy Shields** lives in a single clean XML file: [`mod/Content/Texts/English.xml`](../mod/Content/Texts/English.xml).

---

## 1. Creating a New Language File

1. Copy `mod/Content/Texts/English.xml` to `mod/Content/Texts/<Language>.xml` (using Barotrauma's canonical language folder/file name, e.g., `Russian.xml`, `SimplifiedChinese.xml`, `German.xml`, `French.xml`, `CastilianSpanish.xml`, `LatinamericanSpanish.xml`, `Polish.xml`, `BrazilianPortuguese.xml`, `Japanese.xml`, `Korean.xml`, `Turkish.xml`).
2. Update the root `<infotexts>` header attributes to match Barotrauma's built-in language metadata:
   ```xml
   <infotexts language="Russian" nowhitespace="false" translatedname="Русский">
   ```
   *(Set `nowhitespace="true"` for CJK languages: `Simplified Chinese`, `Traditional Chinese`, `Japanese`.)*
3. Register the file in [`mod/filelist.xml`](../mod/filelist.xml) right next to `English.xml`:
   ```xml
   <Text file="%ModDir%/Content/Texts/Russian.xml" />
   ```
   *(For standalone Steam Workshop translation sub-mods, create a tiny content package with only `filelist.xml` and your `<Text>` XML placed above Aegis Energy Shields in load order.)*

---

## 2. Placeholder & Formatting Rules

Keep all dynamic tokens **exact and untranslated** — Barotrauma and the plugin replace them at runtime:

| Token Style | Examples | Meaning |
|---|---|---|
| Square-bracket tags | `[deg]`, `[level]`, `[pct]`, `[rate]`, `[meters]`, `[emp]`, `[wear]`, `[radius]`, `[scale]`, `[arc]` | Numeric values substituted by UI/HUD code |
| Curly-brace format | `{0}` in `shield.ui.pressure.*`; `{key}`, `{item}`, `{hp}`, `{max}`, `{pct}`, `{bat}`, `{action}`, `{personal}`, `{turret}`, `{discharge}` in HUD, keybind & slot tooltip keys | Depth in meters (`6000m Seal`), bound hotkey labels, item names, conflict warnings, and live HP/battery telemetry |
| Keybind tokens | `[[select]]`, `[[aim]]`, `[[shoot]]` | Resolved automatically to the player's current keybindings |
| XML escapes | `&amp;`, `&lt;`, `&gt;`, `\n` | Standard XML entities & explicit line breaks inside tutorial terminal strings |

---

## 3. Key Sections in `English.xml`

- `entityname.*` / `entitydescription.*` — All 19 base items, 13 base fabrication schematics, 7 Home & Harbor DLC blueprints/archives, and 4 Sub-Editor Item Assemblies.
- `afflictionname.*` / `afflictiondescription.*` — HUD status afflictions (`energyshield_active`, `energyshield_emp_disrupted`, `energyshield_anchored`).
- `connection.*` — `ConnectionPanel` wiring pin labels (keep short technical identifiers readable for sub builders).
- `upgradecategory.*`, `upgradename.*`, `upgradedescription.*`, `weaponslotformat.*` — Outpost Shipyard upgrades & Customize slot headers.
- `technologyname.*` / `technologydescription.*` — Optional Home & Harbor Research Tree nodes.
- `shield.ui.*`, `shield.periscope.*`, `aegis.retrofit.hud.*` — Bridge Console, Periscope Gunner HUD, EVA Retrofit HUD, Controls-tab keybind shortcut (`shield.ui.controls.*`), and the portrait-docked Personal Shield HUD strip — including HUD display mode labels (`shield.ui.hudmode.*`), keybind rebind prompts & conflict warnings (`shield.ui.keybind.*`, `shield.ui.rebindhint`), docked click/depth-confirmation prompts (`shield.ui.clickorkey`, `shield.ui.clickonly`, `shield.ui.discharge.clickorkey`, `shield.ui.confirmoff.*`, `shield.ui.aimtag`, `shield.ui.interference.pip`), and equipped-slot tooltip lines (`shield.ui.slottip.*`). Keep button/badge labels concise so they fit neatly inside compact panels!
- `aegis.tutorial.*` / `aegis.nav.*` — `AEV-01 Aegis Proving Ground` wall signs, nav buttons, and 4 station checklists.
- `aegis.setting.*` — Native **Settings → Mod Settings → Aegis Energy Shields** names and tooltips (`19` settings: `7` server-authoritative balance settings and `12` client-local visual/HUD/keybind preferences).

---

## 4. Validating Your Translation

Before opening a PR or uploading a translation pack, verify well-formed XML and key coverage:

```bash
xmllint --noout mod/Content/Texts/<YourLanguage>.xml
python3 scripts/validate_xml.py mod/
```
