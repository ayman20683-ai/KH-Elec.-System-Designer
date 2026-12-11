# KH Elec. for Revit (add-in)

<div dir="rtl">

ده add-in لـ Revit بيعمل حاجتين:

1. **Panels على الريبون**، وكل زرار فيهم بيعمل شغلانة كاملة بضغطة واحدة. لو الـ add-in بتاع **KH BIM Tools** متسطّب، الـ panels بتتحط جنب أزراره في نفس التاب. ولو مش متسطّب، بتتحط في تاب لوحدها اسمها **KH Elec.**. الـ add-in ده مش بيعمل تاب KH BIM Tools بنفسه أبداً، علشان مايبوّظش الـ add-in اللي التاب ده بتاعه.
2. **اتصال آمن بالذكاء الاصطناعي.** Claude وغيره يقدروا يشتغلوا على الموديل المفتوح قدامك عن طريق الـ MCP server.

</div>

## الريبون

| Panel | الزرار | بيعمل إيه |
|---|---|---|
| Model | **Quick Sync** | Sync with Central بضغطة واحدة: بيكتب comment، وبيعمل relinquish لكل حاجة، وبيعمل save local |
| Model | **Model Health** | Warnings مجمّعة حسب نوعها، In-place families، CAD imports، Links مش متحمّلة، Views مش على شيتات |
| Containment | **Containment Sizer** | تختار Trays أو Trunking أو Conduits، وتكتب الكابلات (أو البرنامج يقرأها من KH_Cables)، فيحسب المقاس ويطبّقه |
| Containment | **Size All** | يراجع كل الـ Trays والـ Trunking والـ Conduits اللي فيها KH_Cables، ويكبّر اللي صغيرة بضغطة واحدة، أو يطلّع تقرير Excel |
| Data | **View Takeoff** | حصر كميات كل اللي ظاهر في الـ View الحالي، على Excel على طول |
| Data | **Model Takeoff** | حصر الموديل كله ومعاه الـ Links، على Excel |
| AI | **Claude Connection** | يوضّح لك هل الـ AI يقدر يوصل لـ Revit دلوقتي ولا لأ |
| My Tools | **Manage** + أزرارك | الأزرار اللي انت عملتها (التفاصيل تحت) |

## KH Containment Sizer: Trays و Trunking و Conduits

<div dir="rtl">

| النظام | بيتعرف إزاي في Revit | قاعدة الحساب |
|---|---|---|
| **Cable Tray** | category اسمها Cable Trays | Fill ‏40% و Spare ‏25%، Touching أو Spaced، ومقاس العرض × العمق |
| **Trunking** | Cable Tray اسم الـ family أو الـ type بتاعها فيه كلمة **trunk** | Fill ‏40% و Spare ‏0% (بتقدر تغيّرهم)، والعرض × الارتفاع |
| **Conduit** | category اسمها Conduits | Fill ‏53% لكابل، و31% لكابلين، و40% لـ 3 أو أكتر، والقطر Ø |

Revit مافيهوش category مخصوصة للـ Trunking، فأغلب الناس بيرسموه كـ Cable Tray وبيسمّوا الـ type مثلاً "Trunking 100x50". علشان كده البرنامج بيتعرف عليه من الاسم. ولو اسم الـ type مختلف، تقدر تختار "trunking" بنفسك من القائمة في الشباك.

**بطريقتين:**

1. **Containment Sizer** (لعناصر معيّنة): حدّد Trays أو Conduits واضغط الزرار.
   - هيفتح لك شباك تكتب فيه الكابلات: الكود من الكتالوج أو الـ OD، والعدد.
   - فوق الجدول فيه فلاتر لقايمة الأكواد: **Catalog** (Elsewedy Power / Elsewedy Fire)، و **Type** (LV / MV / ELV / FIRE)، و **No. of cores**، و **Size mm²**. الكود اللي انت مختاره في أي صف بيفضل زي ما هو حتى لو الفلتر خبّاه من القايمة.
   - النظام بيتحدد لوحده حسب اللي اخترته، والاختيارات اللي ملهاش لازمة بتختفي، زي الـ Formation في الـ Conduit.
   - تضغط **Calculate** تشوف المقاس، وبعدين **Apply**.
   - لازم تختار نوع واحد بس كل مرة: يا Conduits يا Trays.
2. **Size All** (للموديل كله): كل عنصر بتكتب الكابلات بتاعته في parameter اسمه **KH_Cables**، مثلاً:
   `CU-XLPE-4C-95 x6; CU-XLPE-1C-240 x12; OD26.5 x3`
   - الزرار بيراجع الكل ويعرض النتيجة مقسّمة على Trays و Trunking و Conduits: كام صغير، وكام كبير زيادة، وكام مظبوط.
   - وبعدين تختار: تكبّر الصغير بس، أو تظبط الكل، أو تطلّع تقرير Excel.
   - لو الـ parameters مش موجودة في المشروع، الزرار نفسه بيعرض إنه يضيفها.

- النتيجة بتتكتب في **KH_Fill**، مثلاً `31.5% / 40% (300x150, 18 cables)` أو `27.0% / 40% (Ø50, 4 cables)`.
- **الـ Conduit:** لو المقاس المقترح مش موجود في قائمة المقاسات بتاعة الـ conduit type في Revit، البرنامج مش بيغيّر العنصر ده، وبيقولك السبب.
- الحسابات هي هي اللي في الـ MCP server وبتستخدم نفس ملفات الكتالوج. كتالوج السويدي جاي معاه. ولو عايز كتالوج مورّد تاني أو مقاسات Trays مختلفة، استخدم `import_cable_catalog` من الـ AI، أو حط `cables.json` و/أو `containment.json` في `%LOCALAPPDATA%\KH-Elec\data\`.
- الأرقام العربية (٦، ٢٦٫٥) مقبولة.

</div>

## My Tools: زراير بتعملها بنفسك

<div dir="rtl">

لو بتطلب من Claude نفس الحاجة كل شوية (مثلاً *"طلّعلي حصر الأبواب على Excel"*)، قوله: **"احفظها كزرار في My Tools"**.

- هيظهر لك تأكيد في Revit، ولما توافق الزرار بيتضاف على طول في panel اسمه **My Tools**.
- بعد كده الزرار بيشتغل لوحده، من غير ما تحتاج Claude مفتوح.
- الأزرار بتتحفظ كملفات JSON في `%LOCALAPPDATA%\KH-Elec\mytools`، فبتفضل موجودة بعد ما تقفل Revit أو تعمل تحديث للبرنامج.
- الزرار عبارة عن خطوات من نفس الأوامر اللي الـ AI بيستخدمها، فمينفعش يعمل حاجة غير اللي الأوامر دي بتعملها.
- **أوامر KH Clash Manager تنفع خطوات في الزرار**، مثلاً زرار "Weekly Clash" بيشغّل test محفوظ ويطلّع Excel بالـ clashes الجديدة.
  - الخطوة اللي بتاخد وقت (زي clash run) بتشتغل في الخلفية، وتقدر تكمّل شغلك في Revit، وأول ما تخلص الخطوات اللي بعدها بتكمّل لوحدها.
  - الأوامر اللي بتعدّل الموديل من add-in تاني (زي تغيير status) مينفعش تبقى خطوات في زرار، لأن رسالة التأكيد مش هتقدر تكتب اللي هيتغيّر بالظبط.

</div>

## KH Clash Manager

<div dir="rtl">

لو KH Clash Manager متسطّب، الـ installer بيضيف الـ connector اللي بيخلّي الـ AI يستخدمه:
تشغيل الـ clash tests، ومراجعة الـ clashes المحفوظة أو تقارير Navisworks، والـ zoom عليها. التفاصيل في [`clash-connector/README.md`](../clash-connector/README.md).

أي add-in تاني يقدر يضيف أوامر للـ AI عن طريق `KH.Revit.Extensions.ExternalCommands.Register` (بالـ reflection، من غير reference لـ KH.Revit).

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
├── Sizing/                   # KH Containment Sizer engine (C# port of calculations.py) + catalog
├── Extensions/               # public extension point for other add-ins (KH Clash Manager connector)
└── Util/                     # paths, logging, Excel, icons, Revit helpers
```
