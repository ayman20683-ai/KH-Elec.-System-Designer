# KH Elec. MCP Server

<div dir="rtl">

سيرفر **MCP** (Model Context Protocol) بيحوّل حسابات **KH Elec. System Designer** وربط **Revit** لأدوات يقدر يستخدمها أي موديل ذكاء اصطناعي: Claude و ChatGPT و Gemini و DeepSeek، وكمان الموديلات المحلية على Ollama.

الفكرة إن السيرفر بيتكتب **مرة واحدة**، وكل برنامج AI بيدعم MCP يقدر يتوصل بيه من غير ما تغيّر الكود.

</div>

```
 ┌───────────────┐   MCP    ┌──────────────────┐   HTTP    ┌──────────────────────┐
 │ Claude        │◄────────►│                  │◄─────────►│ Revit + pyRevit       │
 │ ChatGPT       │          │  kh-elec-mcp     │           │ (KHElec.extension)    │
 │ Gemini CLI    │          │  (Python)        │           └──────────────────────┘
 │ Cursor/VSCode │          │                  │──► Excel reports (.xlsx)
 │ Ollama (local)│          │  calculations.py │──► Cable catalog (JSON)
 └───────────────┘          └──────────────────┘
```

## الأدوات المتاحة / Tools

| Tool | الوظيفة |
|---|---|
| `search_cables` | البحث في كتالوج الكابلات (الكود، عدد الـ cores، المقطع، الـ OD) |
| `size_cable_tray` | **AUTO**: اختيار أصغر Cable Tray (عرض × عمق)، Touching أو Spaced، بنسبة Fill وSpare |
| `size_trunking` | **AUTO**: اختيار Trunking بنسبة Fill ‏40% (LC / Signal) |
| `size_conduit` | **AUTO**: اختيار مقاس Conduit (Fill ‏53% / 31% / 40% لكابل / كابلين / 3 أو أكتر) |
| `check_fill` | **MANUAL**: مراجعة مقاس انت اخترته بنفسك (Pass/Fail + المساحة المتبقية) |
| `export_excel_report` | تصدير النتائج لتقرير Excel |
| `revit_status` | التأكد من الاتصال بـ Revit |
| `revit_list_containment` | قراءة الـ Cable Trays أو الـ Conduits من الموديل |
| `revit_set_size` ⚠️ | تغيير مقاس عناصر في Revit (بيعدّل الموديل) |
| `revit_set_parameter` ⚠️ | كتابة قيمة parameter على عناصر في Revit (بيعدّل الموديل) |

وفيه كمان Resources (`kh-elec://catalog/cables` و `kh-elec://catalog/containment`)، وPrompt اسمه `design_route`.

> ⚠️ **مهم:** قيم الـ OD الموجودة في `src/kh_elec_mcp/data/cables.json` **تقريبية للتجربة بس**. لازم تستبدلها بقيم كتالوج السويدي 2026 الرسمية قبل ما تستخدم النتايج في أي Submittal. والمقاسات القياسية للـ Trays والـ Trunking والـ Conduits موجودة في `containment.json`، وتقدر تعدّلها حسب المورّد.

---

## 1) التثبيت / Install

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

## 3) ربط Revit (اختياري)

1. ثبّت [pyRevit](https://github.com/pyrevitlabs/pyRevit).
2. في Revit: `pyRevit → Settings → Custom Extension Directories`، وضيف مسار فولدر `mcp-server/revit-bridge` (اللي جواه `KHElec.extension`).
3. في نفس الإعدادات فعّل **Routes Server**، ثم اعمل Save واعمل Reload لـ pyRevit.
4. اتأكد إنه شغال: افتح `http://127.0.0.1:48884/kh-elec/status` في المتصفح، أو اطلب من الموديل يستخدم `revit_status`.

لو Revit على جهاز تاني أو بورت مختلف: `KH_REVIT_URL=http://IP:PORT/kh-elec`.

كل التعديلات على الموديل بتتعمل جوه Transaction واحدة، فتقدر ترجع فيها بـ Undo من Revit. ولو حصل أي خطأ، مفيش أي حاجة بتتغيّر.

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
│   └── bridges/           # revit.py (HTTP client), excel.py
├── revit-bridge/KHElec.extension/startup.py   # runs inside Revit (pyRevit Routes)
├── examples/any_model_chat.py                 # any OpenAI-compatible model
└── tests/
```

To add another engineering program (AutoCAD, ETAP, DIALux, …), add a client in `bridges/` and expose it with a few `@mcp.tool` functions in `server.py`.
