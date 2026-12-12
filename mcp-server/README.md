# KH Elec. MCP Server

<div dir="rtl">

سيرفر **MCP** (Model Context Protocol) بيحوّل حسابات **KH Elec. System Designer** وربط **Revit** لأدوات يقدر يستخدمها أي موديل ذكاء اصطناعي: Claude و ChatGPT و Gemini و DeepSeek، وكمان الموديلات المحلية على Ollama.

الفكرة إن السيرفر بيتكتب **مرة واحدة**، وكل برنامج AI بيدعم MCP يقدر يتوصل بيه من غير ما تغيّر الكود.

</div>

```
 ┌───────────────┐   MCP    ┌──────────────────┐   HTTP    ┌──────────────────────┐
 │ Claude        │◄────────►│                  │◄─────────►│ Revit add-in (C#)     │
 │ ChatGPT       │          │  kh-elec-mcp     │           │ ribbon + My Tools     │
 │ Gemini CLI    │          │  (Python)        │           └──────────────────────┘
 │ Cursor/VSCode │          │                  │──► Excel reports (.xlsx)
 │ Ollama (local)│          │  calculations.py │──► Cable catalog (JSON)
 └───────────────┘          └──────────────────┘
```

## الأدوات المتاحة / Tools

| Tool | الوظيفة |
|---|---|
| `search_cables` | البحث في كتالوج السويدي (الكود، كود السويدي، التركيب، الجهد، عدد الـ cores، المقطع) وبيرجّع الـ OD والوزن |
| `size_cable_tray` | **AUTO**: اختيار أصغر Cable Tray (عرض × عمق)، Touching أو Spaced، بنسبة Fill وSpare |
| `size_trunking` | **AUTO**: اختيار Trunking بنسبة Fill ‏40% (LC / Signal) |
| `size_conduit` | **AUTO**: اختيار مقاس Conduit (Fill ‏53% / 31% / 40% لكابل / كابلين / 3 أو أكتر) |
| `check_fill` | **MANUAL**: مراجعة مقاس انت اخترته بنفسك (Pass/Fail + المساحة المتبقية) |
| `export_excel_report` | تصدير النتائج لتقرير Excel |
| `revit_status` / `revit_list_links` | الاتصال بـ Revit والموديل المفتوح والـ Links |
| `revit_count_elements` | عدّ عناصر category في الموديل وفي كل Link، مع الإجمالي |
| `revit_list_elements` | قائمة العناصر (id، Family، Type، Level) والـ parameters اللي تختارها |
| `revit_takeoff` / `revit_export_takeoff` | حصر كميات (عدد، طول، مساحة، حجم)، أو تصديره لـ Excel |
| `revit_export_elements` | تصدير عناصر بالـ parameters بتاعتها لـ Excel |
| `revit_model_health` | فحص حالة الموديل قبل ما تبعته |
| `revit_select_elements` | تحديد عناصر في Revit وعمل zoom عليها |
| `revit_set_parameter` ⚠️ | كتابة قيمة parameter (بيعدّل الموديل) |
| `revit_set_containment_size` ⚠️ | تغيير مقاس Cable Tray أو Conduit (بيعدّل الموديل) |
| `revit_sync_with_central` ⚠️ | Sync with Central |
| `revit_size_containment` | KH Containment Sizer جوه Revit: معاينة المقاس المناسب للـ Trays والـ Trunking والـ Conduits (من الكابلات اللي تديهاله أو من KH_Cables) |
| `revit_apply_containment_sizes` ⚠️ | تطبيق المقاسات وكتابة KH_Fill، وفيه اختيار إنه يكبّر الصغير بس |
| `revit_export_containment_sizes` | تقرير على Excel |
| `revit_add_kh_parameters` ⚠️ | إضافة الـ parameters اللي اسمها KH_Cables و KH_Fill للمشروع |
| `revit_add_my_tool` / `revit_list_my_tools` / `revit_remove_my_tool` | حفظ شغلانة بتكررها كزرار دايم في My Tools |
| `revit_clash_sources` / `revit_clash_run` | **KH Clash Manager:** المصادر (الموديل والـ Links) وتشغيل clash test بنوع Hard أو Clearance (بيتعمل في الذاكرة ومش بيتحفظ) |
| `revit_clash_summary` / `revit_clash_list` | ملخص وقائمة للـ clashes المحفوظة في الموديل، أو آخر run، أو تقرير Navisworks |
| `revit_clash_import_navisworks` | قراءة تقرير Navisworks (XML) |
| `revit_clash_show` / `revit_clash_snapshot` | إظهار الـ clash في الـ view (select / zoom / isolate)، أو حفظ صورة PNG ليها |
| `revit_clash_tests` / `revit_clash_save_test` ⚠️ | الـ clash tests المحفوظة في الموديل، وحفظ setup آخر run كـ test تقدر تشغّله تاني بالاسم |
| `revit_clash_export_excel` | تقرير Excel: شيت ملخص، وشيت بكل الـ clashes تقدر تعمل عليه filter، وكل status بلون |
| `revit_clash_saving_status` | هل KH Clash Manager يقدر يحفظ في الموديل ده ولا لأ |
| `revit_clash_update` ⚠️ | تغيير الـ status والـ assignee والـ priority، أو إضافة comment للـ clashes المحفوظة |
| `revit_clash_save_preview` / `revit_clash_save_run` ⚠️ | معاينة حفظ آخر run، وبعدين حفظه بنفس المعاينة بالظبط |
| `revit_job_status` | نتيجة أمر طويل: لو الأمر خد أكتر من 40 ثانية بيرجع `job_id`، والـ AI بيسأل عليه بالأداة دي |
| `revit_instances` / `revit_use_instance` | لو فاتح أكتر من Revit: يعرضهم (النسخة والموديل) وتختار تشتغل على أنهي واحد |
| `import_cable_catalog` / `reset_cable_catalog` | استيراد كتالوج مورّد تاني (Excel أو CSV) بدل كتالوج السويدي، بمعاينة الأول. الـ Containment Sizer جوه Revit بيستخدمه هو كمان |
| `list_rules` / `remember_rule` / `forget_rule` | قواعد المستخدم (عامة أو لمشروع): تفضيلات، وتعليقات مراجعين، وغلطات وحلها. الـ AI بيقراها قبل أي شغلانة |
| `set_default` | افتراضيات الحساب (fill / spare / formation / method للـ trays والـ trunking). أدوات الحساب والـ Containment Sizer جوه Revit بيستخدموها لو القيمة ماتبعتتش |
| `save_command` / `list_commands` / `run_command` / `delete_command` | مكتبة أوامر: شغلانة نجحت تتحفظ بإسم (خطوات أدوات بـ `{placeholders}`) وتتشغل تاني. الأمر الطويل بيرجع `job_id` |
| `export_library` / `import_library` | تصدير القواعد والافتراضيات والأوامر لملف واحد للفريق، واستيرادها بمعاينة الأول |
| `import_code_document` / `search_code` / `get_code_section` / `list_code_documents` | الكود الكهربي (NEC أو الكود المصري أو غيره) من نسختك انت (PDF أو Markdown): بيتعمله فهرس على جهازك، والـ AI بيرد برقم البند والصفحة والإصدار. نفس الفهرس بيستخدمه زرار **Code Search** في Revit للبحث من غير AI. نص الكود مش بيتوزّع مع البرنامج. ومن سطر الأوامر: `kh-elec-mcp --import-code FILE --code NEC --edition 2017` |
| `nec_ampacity` / `nec_select_conductor` / `nec_voltage_drop` / `nec_egc_size` | حسابات NEC 2017: الـ ampacity (Table 310.15(B)(16) مع معاملات الحرارة وعدد الموصلات و 110.14(C))، اختيار الموصل من الحمل (210.19(A)(1) / 215.2(A)(1) والبريكر 240.4 / 240.6 وهبوط الجهد)، هبوط الجهد (Chapter 9 Table 9)، والأرضي (Table 250.122). كل نتيجة معاها رقم البند. المقاسات المترية بتاخد قيم أصغر مقاس AWG أقل منها |
| `nec_conduit_fill` / `nec_tray_fill` | fill الكوندويت (Chapter 9 Tables 1 / 4 / 5) والـ cable tray حسب 392.22 (multiconductor و single و فوق 2000 V)، بكابلات الكتالوج مباشرة |
| `check_for_updates` | هل فيه نسخة أحدث من الـ Setup على GitHub (بيسأل بس لما تطلب، ومش بيسطّب حاجة) |

الأدوات اللي عليها ⚠️ **بتظهر للمستخدم رسالة تأكيد جوه Revit** قبل ما تتنفذ، وتقدر ترجع فيها بـ Ctrl+Z.
أدوات `revit_clash_*` محتاجة KH Clash Manager متسطّب ومعاه الـ connector (التفاصيل في [`clash-connector/README.md`](../clash-connector/README.md)).

وفيه كمان Resources (`kh-elec://catalog/cables` و `kh-elec://catalog/containment`)، وPrompt اسمه `design_route`.

> 📗 **الكتالوج:** `src/kh_elec_mcp/data/cables.json` فيه **كتالوجات السويدي للـ Power Cables والـ Fire Cables** (حوالي 2390 كابل: 0.6/1 kV لحد 18/30 kV، وأسلاك 450/750 V، وكابلات Fire Resistant و Fire Alarm)، بالقطر الخارجي والوزن وكود السويدي (`product_code`) زي ما هما مكتوبين في الكتالوج. الملف ده بيتعمل بالسكريبت `tools/elsewedy_catalog.py` (و `tools/elsewedy_fire.py` لكتالوج الحريق) من نسخة Markdown من الكتالوجين. في كتالوج الحريق، `MX1-TLA5` محسوب 5 cores من الكود والوزن لأن الجداول مش كاتباه. كابلات الإشارة والداتا مش من الكتالوج، وعليها `approximate: true`. لو عايز مورّد تاني استخدم `import_cable_catalog`.
>
> | الكابل | الكود |
> |---|---|
> | 0.6/1 kV نحاس XLPE من غير تسليح، 4×95 | `CU-XLPE-4C-95` |
> | نفس الكابل بتسليح سلك (SWA) أو شريط (STA) | `CU-XLPE-SWA-4C-95` / `CU-XLPE-STA-4C-95` |
> | 1 core بتسليح ألومنيوم (AWA / ATA) | `CU-XLPE-AWA-1C-240` / `CU-XLPE-ATA-1C-240` |
> | 4 cores بـ reduced neutral (‏95 + 50) | `CU-XLPE-4C-95/50` |
> | ألومنيوم، أو عزل PVC | `AL-XLPE-4C-95` / `CU-PVC-4C-95` |
> | جهود تانية (1.8/3 لحد 18/30 kV) | `CU-XLPE-1C-240-6/10KV` |
> | أسلاك المباني 450/750 V (مجدول / مرن / مصمت) | `CU-PVC-1C-2.5-750V` / `...-750V-FLEX` / `...-750V-SOLID` |
> | كابلات حريق Fire Resistant (Mica/XLPE/LS0H) 0.6/1 kV، من غير تسليح / SWA | `FR-CU-MICA-XLPE-LS0H-4C-95` / `FR-CU-MICA-XLPE-SWA-LS0H-4C-95` |
> | نفس الـ SWA حسب BS 7846 فئة F120 أو F2 | `FR-CU-MICA-XLPE-SWA-LS0H-4C-95-F120` / `...-F2` |
> | كابلات حريق single core (‏450/750 V، أو 0.6/1 kV بـ AWA) | `FR-CU-MICA-LS0H-1C-2.5` / `FR-CU-MICA-XLPE-AWA-LS0H-1C-95` |
> | كابلات حريق multi core بشاشة (OS)، 1.5 و 2.5 مم² لحد 37 core | `FR-CU-MICA-XLPE-OS-LS0H-7C-1.5` / `FR-CU-MICA-XLPE-OS-SWA-LS0H-7C-1.5` |
> | كابلات حريق multi pair / multi triple ‏500 V | `FR-CU-MICA-OS-LS0H-5P-1.5` / `FR-CU-MICA-XLPE-OS-LS0H-5T-1.5` |
> | كابلات إنذار الحريق Fire Alarm ‏500 V (مجدول / بشاشة / مصمت / مرن) | `FA-CU-PVC-2C-1.5` / `...-OS` / `...-SOLID` / `...-FLEX` |
> 
> وكمان تقدر تكتب كود السويدي نفسه في البحث، زي `CX1-T104-U16` أو `MX1-TL04-W16` أو `FA009004`.
>
> والمقاسات القياسية للـ Trays والـ Trunking والـ Conduits موجودة في `containment.json`، وتقدر تعدّلها حسب المورّد.

---

## أوضاع التشغيل / Profiles

| الأمر | الفايدة |
|---|---|
| `kh-elec-mcp` | كل الأدوات (حوالي 46) |
| `kh-elec-mcp --tools light` | حوالي 21 أداة للاستخدام اليومي. أحسن مع الموديلات المحلية الصغيرة (Ollama و LM Studio). الـ installer بيستخدمه مع LM Studio لوحده |
| `kh-elec-mcp --read-only` | من غير أي أداة بتعدّل الموديل. مناسب للمراجعة أو لو عايز تجرّب موديل جديد بأمان |

وتقدر تحددهم كمان بالـ environment variables: `KH_ELEC_TOOLS=light` و `KH_ELEC_READ_ONLY=1`. وفيه كمان `KH_JOB_WAIT`: عدد الثواني اللي الأداة بتستناها قبل ما ترجّع `job_id` (الافتراضي 40).

---

## 1) التثبيت / Install

أسهل طريقة إنك تنزّل **Setup.exe** (التفاصيل في الـ README الرئيسي)، ومش هتحتاج Python. الخطوات اللي تحت دي للي عايز يشغّله من السورس.

محتاج Python 3.10 أو أحدث.

```bash
cd mcp-server
python -m venv .venv
# Windows:
.venv\Scripts\activate
# Linux / macOS:
source .venv/bin/activate

pip install -e .
```

للتجربة: `kh-elec-mcp` (السيرفر هيستنى على stdio، اقفله بـ Ctrl+C).

مسار الملف التنفيذي على Windows هيبقى مثلاً:
`C:\path\to\mcp-server\.venv\Scripts\kh-elec-mcp.exe`، واستخدمه في الإعدادات اللي تحت.

---

## 2) الربط بموديلات الذكاء الاصطناعي

### Claude Desktop
افتح `Settings → Developer → Edit Config` وضيف:
```json
{
  "mcpServers": {
    "kh-elec": {
      "command": "C:\\path\\to\\mcp-server\\.venv\\Scripts\\kh-elec-mcp.exe",
      "env": { "KH_EXPORT_DIR": "C:\\Users\\you\\Documents\\KH-Reports" }
    }
  }
}
```

### Claude Code
```bash
claude mcp add kh-elec -- C:\path\to\mcp-server\.venv\Scripts\kh-elec-mcp.exe
```

### Cursor (`.cursor/mcp.json`) / Gemini CLI (`~/.gemini/settings.json`)
```json
{ "mcpServers": { "kh-elec": { "command": "C:\\path\\to\\.venv\\Scripts\\kh-elec-mcp.exe" } } }
```

### VS Code + GitHub Copilot (`.vscode/mcp.json`)
```json
{ "servers": { "kh-elec": { "type": "stdio", "command": "C:\\path\\to\\.venv\\Scripts\\kh-elec-mcp.exe" } } }
```

### ChatGPT وأي Client بيتصل عن بُعد (Remote)
شغّل السيرفر بـ HTTP:
```bash
kh-elec-mcp --http --port 8000      # http://127.0.0.1:8000/mcp
```
ChatGPT محتاج رابط **HTTPS عام**. تقدر تعمله بـ tunnel زي `cloudflared tunnel --url http://localhost:8000`، وبعدين تضيف الرابط (`.../mcp`) كـ Connector في ChatGPT.
> 🔒 السيرفر **مافيهوش تسجيل دخول** (authentication). ما تفتحوش على الإنترنت وRevit متوصل، لأن أي حد معاه الرابط يقدر يعدّل الموديل. استخدم الـ tunnel للتجربة بس، أو حط السيرفر ورا Reverse Proxy عليه Authentication.

### Ollama (موديلات محلية) و DeepSeek و OpenAI و Gemini API و OpenRouter
فيه سكريبت جاهز بيوصّل أي موديل بيدعم OpenAI-compatible API بالسيرفر:
```bash
pip install -e ".[examples]"

# Ollama محلي (مجاني، من غير إنترنت):
ollama pull qwen3:8b
set MODEL_BASE_URL=http://localhost:11434/v1
set MODEL_NAME=qwen3:8b
python examples/any_model_chat.py
```
لو عايز تغيّر الموديل، غيّر بس `MODEL_BASE_URL` و`MODEL_NAME` و`MODEL_API_KEY` (فيه أمثلة في أول الملف). لازم الموديل يدعم **tool calling**.

---

## 3) ربط Revit

ده بيتعمل من خلال الـ add-in اللي في `revit-addin/`، وأسهل طريقة إنك تستخدم الـ installer اللي في فولدر `installer/`. التفاصيل في [`revit-addin/README.md`](../revit-addin/README.md).

مش محتاج تعمل أي إعدادات: الـ add-in أول ما يفتح بيكتب ملف فيه رقم البورت ومفتاح سري (token) في `%LOCALAPPDATA%\KH-Elec\instances\`، والسيرفر بيقرأه لوحده.

---

## مثال محادثة

> **You:** عندي 6 كابلات 4×95 و 12 كابل 1×240 ماشيين على Tray واحدة Touching، اختارلي المقاس وصدّر تقرير.
>
> **AI:** → `search_cables` → `size_cable_tray` → `export_excel_report`
> "المقاس المناسب 300×150، الـ Fill ‏31.5% (أقل من الحد 40%)، ومحسوب Spare ‏25%. التقرير اتحفظ في ..."

---

## Development

```bash
pip install -e ".[dev]"
pytest
```

```
mcp-server/
├── src/kh_elec_mcp/
│   ├── server.py          # MCP tools / resources / prompts
│   ├── calculations.py    # engineering logic (no MCP code, unit-tested)
│   ├── data/              # cables.json, containment.json
│   └── bridges/           # revit.py (client for the Revit add-in), excel.py
├── examples/any_model_chat.py                 # any OpenAI-compatible model
└── tests/
```

To add another engineering program (AutoCAD, ETAP, DIALux, …), add a client in `bridges/` and expose it with a few `@mcp.tool` functions in `server.py`.
