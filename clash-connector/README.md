# KH Clash Manager ⇄ AI connector

<div dir="rtl">

حتة صغيرة بتوصّل **KH Clash Manager** بالـ AI (Claude وغيره) عن طريق الـ add-in بتاع KH BIM Tools.

- **KH Clash Manager نفسه مفيش فيه أي تعديل.** الـ connector ده add-in لوحده، بيستخدم الـ public classes بتاعة Clash Manager زي ما هي، فالنتايج بتطلع هي هي اللي بتشوفها في شباك Clash Manager.
- بيشتغل بس لو **الاتنين** متسطّبين: KH Clash Manager والـ KH BIM Tools add-in. لو واحد منهم مش موجود، مش بيعمل أي حاجة، ومستحيل يوقّف Revit وهو بيفتح.
- **مش بيكتب حاجة في الموديل:** بيقرا الـ clashes المحفوظة، والـ detection runs بتفضل في الذاكرة بس، وتقارير Navisworks بيقراها وخلاص. حتى الـ isolate والـ hide بيتعملوا في الـ view بشكل مؤقت (Temporary View Mode).
- **علشان تحفظ** run أو تغيّر status أو assignee، استخدم شباك KH Clash Manager زي ما انت متعوّد.

</div>

## Commands (AI → Revit)

| Command | MCP tool | What it does |
|---|---|---|
| `clash_sources` | `revit_clash_sources` | Host + links, and the clash categories present in each |
| `clash_run` | `revit_clash_run` | Hard / clearance test between set A and set B (in memory) |
| `clash_import_navisworks` | `revit_clash_import_navisworks` | Read a Navisworks clash report (XML) |
| `clash_summary` | `revit_clash_summary` | Counts by status, test, type, discipline pair, category pair |
| `clash_list` | `revit_clash_list` | Filtered, paged list (ids `M-0001` model / `R-0001` run / `N-0001` Navisworks) |
| `clash_show` | `revit_clash_show` | Select / zoom / isolate / hide / reset in the active view |
| `clash_snapshot` | `revit_clash_snapshot` | PNG of the view framed on a saved clash |

Example: *"اعمل clash بين الـ Ducts والـ Structural Framing في لينك الإنشائي بـ clearance ‏50 مم، وقولّي أكتر دور فيه مشاكل، ووريني أول واحدة."*

## How it plugs in

```
Revit
├── KH.Revit (KH BIM Tools)           ── AI bridge, Extensions.ExternalCommands.Register(...)
├── KH.ClashManager (unchanged)       ── detection, records, Navisworks, navigation
└── KH.ClashManager.AiConnector       ── after ApplicationInitialized: finds both by name and
                                          registers clash_* through reflection (API version 1)
```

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
