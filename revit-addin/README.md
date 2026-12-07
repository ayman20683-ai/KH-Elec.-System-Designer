# KH Elec. for Revit (add-in)

<div dir="rtl">

ده add-in لـ Revit بيعمل حاجتين:

1. **تاب "KH Elec." على الريبون** فيه أزرار، كل زرار بيعمل شغلانة كاملة بضغطة واحدة.
2. **اتصال آمن بالذكاء الاصطناعي.** Claude وغيره يقدروا يشتغلوا على الموديل المفتوح قدامك عن طريق الـ MCP server.

</div>

## الريبون

| Panel | الزرار | بيعمل إيه |
|---|---|---|
| Model | **Quick Sync** | Sync with Central بضغطة واحدة: بيكتب comment، وبيعمل relinquish لكل حاجة، وبيعمل save local |
| Model | **Model Health** | Warnings مجمّعة حسب نوعها، In-place families، CAD imports، Links مش متحمّلة، Views مش على شيتات |
| Containment | **Tray Sizer** | تختار Trays، وتكتب الكابلات (أو البرنامج يقرأها من KH_Cables)، فيحسب المقاس ويطبّقه |
| Containment | **Size All Trays** | يراجع كل الـ Trays اللي فيها KH_Cables، ويكبّر اللي صغيرة بضغطة واحدة، أو يطلّع تقرير Excel |
| Data | **View Takeoff** | حصر كميات كل اللي ظاهر في الـ View الحالي، على Excel على طول |
| Data | **Model Takeoff** | حصر الموديل كله ومعاه الـ Links، على Excel |
| AI | **Claude Connection** | يوضّح لك هل الـ AI يقدر يوصل لـ Revit دلوقتي ولا لأ |
| My Tools | **Manage** + أزرارك | الأزرار اللي انت عملتها (التفاصيل تحت) |

## KH Tray Sizer

<div dir="rtl">

**بطريقتين:**

1. **Tray Sizer** (لـ Trays معيّنة): حدّد الـ Trays واضغط الزرار. هيفتح لك شباك تكتب فيه الكابلات: الكود من الكتالوج أو الـ OD، والعدد. تختار Touching/Spaced ونسبة الـ Fill والـ Spare، تضغط **Calculate** تشوف النتيجة، وبعدين **Apply**.
2. **Size All Trays** (للموديل كله): كل Tray بتكتب الكابلات بتاعتها في parameter اسمه **KH_Cables**، مثلاً:
   `CU-XLPE-4C-95 x6; CU-XLPE-1C-240 x12; OD26.5 x3`
   الزرار بيراجعهم كلهم ويقولك قد إيه صغيرة وقد إيه كبيرة زيادة، وتختار: تكبّر الصغيرة بس، أو تظبط الكل، أو تطلّع تقرير Excel.
   لو الـ parameters مش موجودة في المشروع، الزرار نفسه بيعرض إنه يضيفها (KH_Cables و KH_Fill).

- النتيجة بتتكتب في **KH_Fill**، مثلاً `31.5% / 40% (300x150, 18 cables)`.
- الحسابات هي هي اللي في الـ MCP server وبتستخدم نفس ملفات الكتالوج. علشان تحط كتالوج السويدي الرسمي، حط `cables.json` في `%LOCALAPPDATA%\KH-Elec\data\`، وبياخد أولوية على الكتالوج اللي جاي مع البرنامج.
- الأرقام العربية (٦، ٢٦٫٥) مقبولة.

</div>

## My Tools: زراير بتعملها بنفسك

<div dir="rtl">

لو بتطلب من Claude نفس الحاجة كل شوية (مثلاً *"طلّعلي حصر الأبواب على Excel"*)، قوله: **"احفظها كزرار في My Tools"**.

- هيظهر لك تأكيد في Revit، ولما توافق الزرار بيتضاف على طول في panel اسمه **My Tools**.
- بعد كده الزرار بيشتغل لوحده، من غير ما تحتاج Claude مفتوح.
- الأزرار بتتحفظ كملفات JSON في `%LOCALAPPDATA%\KH-Elec\mytools`، فبتفضل موجودة بعد ما تقفل Revit أو تعمل تحديث للبرنامج.
- الزرار عبارة عن خطوات من نفس الأوامر اللي الـ AI بيستخدمها، فمينفعش يعمل حاجة غير اللي الأوامر دي بتعملها.

</div>

## الأمان

- الاتصال **من نفس الجهاز بس** (`localhost`)، وكل طلب لازم يكون معاه مفتاح عشوائي (token) بيتعمل جديد كل مرة Revit يفتح. المفتاح ده متخزن في فولدر المستخدم.
- الطلبات اللي جاية من المتصفح (اللي فيها header اسمه `Origin`) بتترفض.
- **أي أمر بيعدّل الموديل بيطلع لك رسالة تأكيد في Revit** فيها اللي هيتعمل بالظبط. كل أمر بيتنفذ في Transaction واحدة، فـ Ctrl+Z واحدة بترجعه.
- لو Revit مشغول (فيه dialog مفتوح مثلاً) أكتر من 60 ثانية، الطلب بيتلغي **ومش بيتنفذ بعدين فجأة**.
- كل الأوامر بتتسجل في `%LOCALAPPDATA%\KH-Elec\logs`.

## Build

محتاج تعمل الـ build على Windows، ومحتاج .NET SDK 10. مش لازم يكون Revit متسطّب على جهاز الـ build، لأن مكتبات الـ Revit API بتيجي من NuGet (`Nice3point.Revit.Api`).

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1   # بيعمل build لـ Revit 2024 و 2025 و 2026 و 2027
installer\install.cmd                                           # بيسطّب الـ add-in والـ MCP server ويربطهم بـ Claude
```

| Configuration | Revit | Framework |
|---|---|---|
| `Release R24` | 2024 | .NET Framework 4.8 |
| `Release R25` | 2025 | .NET 8 |
| `Release R26` | 2026 | .NET 8 |
| `Release R27` | 2027 | .NET 10 |

## إزاي تضيف أمر جديد

<div dir="rtl">

كل أمر بيتسجل مرة واحدة في `Commands/` كـ `BridgeCommand`، وبعدها تقدر تستخدمه من 3 أماكن: الـ AI، وأزرار الريبون، وأزرار My Tools.

</div>

```csharp
CommandRegistry.Add(new BridgeCommand
{
    Name = "count_rooms",
    Description = "Count rooms per level.",
    Modifies = false,                 // true = the user confirms before it runs
    Run = ctx => new FilteredElementCollector(ctx.Doc)
        .OfCategory(BuiltInCategory.OST_Rooms).GetElementCount(),
});
```

وبعد كده ضيف له tool في `mcp-server/src/kh_elec_mcp/server.py`:
`await _revit(revit.call("count_rooms"))`.

```
KH.Revit/
├── App.cs                    # Revit entry point: ribbon + AI bridge
├── Bridge/                   # localhost HTTP server + main-thread dispatcher (ExternalEvent)
├── Commands/                 # every action, by name (shared by AI, ribbon, My Tools)
├── Ribbon/                   # ribbon buttons and result dialogs
├── MyTools/                  # user-made buttons (JSON → ribbon)
├── Sizing/                   # KH Tray Sizer engine (C# port of calculations.py) + catalog
└── Util/                     # paths, logging, Excel, icons, Revit helpers
```
