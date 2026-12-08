# KH Clash Manager ⇄ AI connector

<div dir="rtl">

حتة صغيرة بتوصّل **KH Clash Manager** بالـ AI (Claude وغيره) عن طريق الـ add-in بتاع KH Elec.

- **KH Clash Manager نفسه مفيش فيه أي تعديل.** الـ connector ده add-in لوحده، بيستخدم الـ public classes بتاعة Clash Manager زي ما هي، فالنتايج بتطلع هي هي اللي بتشوفها في شباك Clash Manager.
- بيشتغل بس لو **الاتنين** متسطّبين: KH Clash Manager والـ add-in بتاع KH Elec. لو واحد منهم مش موجود، مش بيعمل أي حاجة، ومستحيل يوقّف Revit وهو بيفتح.
- **القراءة مش بتغيّر حاجة:** الـ detection runs بتفضل في الذاكرة بس، وتقارير Navisworks بيقراها وخلاص، والـ isolate والـ hide بيتعملوا في الـ view بشكل مؤقت (Temporary View Mode).
- **الحفظ في الموديل** (status و assignee و priority و comments، وحفظ run) بيعدّي على 3 حمايات:
  1. لازم زرار **Enable saving** في شباك KH Clash Manager يكون شغّال. الـ AI مش بيقدر يشغّله.
  2. الـ add-in بتاع KH Elec. بيطلع لك رسالة تأكيد في Revit فيها اللي هيتغيّر بالظبط.
  3. KH Clash Manager بيكتب اسم مستخدم Revit والوقت، وبيرفض التعديل لو حد تاني غيّر الـ clash في نفس الوقت.
- حفظ الـ run بيتعمل على خطوتين: **preview** تشوف فيه هيتعمل إيه، وبعدين **save** بنفس الـ preview بالظبط. ولو الموديل اتغيّر في النص، الحفظ بيترفض.

</div>

## Commands (AI → Revit)

| Command | MCP tool | What it does |
|---|---|---|
| `clash_sources` | `revit_clash_sources` | Host + links, and the clash categories present in each |
| `clash_run` | `revit_clash_run` | Hard / clearance test between set A and set B, or a saved test by name (in memory) |
| `clash_import_navisworks` | `revit_clash_import_navisworks` | Read a Navisworks clash report (XML) |
| `clash_summary` | `revit_clash_summary` | Counts by status, test, type, discipline pair, category pair |
| `clash_list` | `revit_clash_list` | Filtered, paged list (ids `M-0001` model / `R-0001` run / `N-0001` Navisworks) |
| `clash_show` | `revit_clash_show` | Select / zoom / isolate / hide / reset in the active view |
| `clash_snapshot` | `revit_clash_snapshot` | PNG of the view framed on a saved clash |
| `clash_tests` | `revit_clash_tests` | Clash tests saved in the model (Clash Manager's Saved tests) |
| `clash_save_test` ⚠️ | `revit_clash_save_test` | Save the last run's setup as a reusable test (same name replaces it) |
| — (MCP side) | `revit_clash_export_excel` | Excel report: Summary + filterable Clashes sheet, status colours |
| `clash_export_excel` | (My Tools step) | Excel report written inside Revit, to Documents\KH-Elec\Exports, so a button works without the AI |
| `clash_saving_status` | `revit_clash_saving_status` | Saving switch, model set up or not, stored clashes |
| `clash_update` ⚠️ | `revit_clash_update` | Status / assignee / priority / append comment on saved clashes (one transaction) |
| `clash_save_preview` | `revit_clash_save_preview` | What saving the last run would create / update / leave for your decision |
| `clash_save_run` ⚠️ | `revit_clash_save_run` | Save the last run exactly as previewed |

⚠️ = writes to the model: Revit asks you first, and KH Clash Manager's "Enable saving" must be on.

Example: *"اعملّي زرار في My Tools اسمه Weekly Clash، يشغّل التست Ducts vs Beams ويطلّع Excel بالـ clashes الجديدة."*

Example: *"شغّل التست المحفوظ Ducts vs Beams، وطلّعلي تقرير Excel بالـ clashes الجديدة بس."*

Example: *"خلّي كل الـ clashes بين الـ Cable Trays والـ Beams اللي في Level 02 بـ status Reviewed، وأسندها لأحمد."*

Example: *"اعمل clash بين الـ Ducts والـ Structural Framing في لينك الإنشائي بـ clearance ‏50 مم، وقولّي أكتر دور فيه مشاكل، ووريني أول واحدة."*

## How it plugs in

```
Revit
├── KH.Revit (KH Elec.)               ── AI bridge, Extensions.ExternalCommands.Register(...)
├── KH.ClashManager (unchanged)       ── detection, records, Navisworks, navigation
└── KH.ClashManager.AiConnector       ── after ApplicationInitialized: finds both by name and
                                          registers clash_* through reflection (API version 1)
```

- Commands that write register with a `describe` function (second `Register` overload), so the confirmation dialog states the exact change. With an older KH Elec. add-in without it, the write commands are simply not offered.
- Only BCL and Revit types cross between the add-ins (`Action<UIApplication, IDictionary<string, object>, Action<object>, Action<string>>`), so the two never share JSON libraries or each other's types.
- Results that arrive later (a detection run raised by Clash Manager's own ExternalEvent, a Navisworks file read on a worker thread) complete through the callback. The bridge waits up to 14 minutes.

## Build & install

<div dir="rtl">

لازم KH Clash Manager يكون متسطّب على جهاز الـ build، لأن الـ connector بيعمل reference للـ DLLs بتاعته من
`%APPDATA%\Autodesk\Revit\Addins\<year>\KH.ClashManager\` (من غير ما ينسخها).
`installer\build.ps1` بيعمل build للـ connector لوحده لكل إصدار Revit فيه Clash Manager، و `installer\install.cmd` بيسطّبه في
`%LOCALAPPDATA%\KH-Elec\app\Revit<year>\clash\` ومعاه ملف `.addin` خاص بيه. يعني فولدر KH Clash Manager نفسه مش بيتلمس.

</div>

```powershell
dotnet build clash-connector\KH.ClashManager.AiConnector -c "Release R26" -p:ClashManagerDir=D:\path\to\KH.ClashManager\
```
