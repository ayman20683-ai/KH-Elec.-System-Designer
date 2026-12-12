# KH Elec. BIM Tools: خطة المشروع

<div dir="rtl">

الهدف: مجموعة أدوات جوه برامج Autodesk. فيها أزرار على الريبون، وفيها كمان ذكاء اصطناعي يقدر يشتغل على الموديل المفتوح عن طريق MCP، والمستخدم يقدر يحوّل أي شغلانة بيكررها لزرار دايم.

## الشكل العام

</div>

```
 AI (Claude / ChatGPT / Gemini / Ollama)
        │  MCP
 ┌──────▼───────────┐
 │  kh-elec-mcp     │  Python: tools + KH sizing engine + Excel
 └──────┬───────────┘
        │  localhost HTTP + token (one instance file per running program)
 ┌──────▼──────┬──────────────┬──────────────┐
 │ Revit add-in│ AutoCAD /    │ Navisworks   │
 │ (done)      │ Civil 3D     │ (phase 4)    │
 │             │ (phase 3)    │              │
 └─────────────┴──────────────┴──────────────┘
   each one: ribbon tab + command registry + My Tools + confirm-before-change
```

<div dir="rtl">

البرامج كلها هتمشي على نفس الطريقة: كل برنامج له add-in بيفتح `POST /call` على `localhost`، وبيكتب ملف في `%LOCALAPPDATA%\KH-Elec\instances\<product>-<pid>.json`. يعني لما نضيف برنامج جديد، بنكتب الأوامر بتاعته بس.

## المراحل

### المرحلة 1: Revit (اتعملت ✅)
- Panels الـ add-in (في تاب KH BIM Tools لو موجود، أو في تاب KH Elec.) فيها Quick Sync و Model Health و View/Model Takeoff و Claude Connection
- اتصال AI آمن: localhost بس، وtoken، وتأكيد قبل أي تعديل، وUndo واحد يرجّع الأمر
- الأوامر: عدّ وقوائم مع الـ Links، وحصر كميات، وExcel، وparameters، ومقاسات Trays/Conduits، وSync
- **My Tools:** الـ AI يحفظ شغلانة كزرار دايم، والزرار يشتغل من غير AI
- installer للمستخدم الحالي من غير صلاحيات Admin، وبيربط Claude Desktop و Claude Code لوحده
- MCP server فيه حسابات KH (Tray و Trunking و Conduit)

### المرحلة 2: Revit (التوسعة)
- [x] **KH Containment Sizer جوه Revit** للـ Trays والـ Trunking والـ Conduits: Containment Sizer و Size All و KH_Cables/KH_Fill وتقرير Excel وأدوات AI
- [ ] قراءة الكابلات أوتوماتيك من الـ Electrical Circuits بدل ما تكتبها في KH_Cables
- [ ] **Purge & Audit** للموديل والـ Links
- [ ] **Link Manager:** تحميل Links على worksets، وreload/unload
- [x] **ربط KH Clash Manager بالـ AI** (`clash-connector/`): تشغيل clash tests، ومراجعة الـ clashes المحفوظة وتقارير Navisworks، و zoom/isolate، و snapshots. Clash Manager نفسه متعدّلش، وزرار Clash Manager بيظهر في تاب KH BIM Tools
- [x] Clash: الـ AI يغيّر الـ status والـ assignee والـ priority والـ comments، ويحفظ الـ runs (عن طريق SaveService بتاع Clash Manager، وبتأكيد من المستخدم)
- [x] Clash: تقرير Excel للـ clashes، وحفظ الـ clash tests وتشغيلها تاني بالاسم (Saved Tests)
- [x] Clash: أزرار في My Tools لتست محفوظ (تشغيل + تقرير بضغطة واحدة)، والـ My Tools بقت بتستنى الخطوات اللي بتخلص بعدين
- [ ] **Place from CSV:** وضع families من شيت إحداثيات (E/N/Z/rotation)
- [ ] **Excel Sync:** تصدّر، وتعدّل في Excel، وترجّع القيم للموديل
- [ ] **Builders Work:** فتحات وsleeves في أماكن اختراق MEP للحوائط والبلاطات
- [ ] **Supports / Hangers** للـ Trays والـ Conduits

### المرحلة 3: AutoCAD و Civil 3D
- [ ] add-in بالـ AutoCAD .NET API (`DocumentManager.ExecuteInCommandContextAsync` بيقوم بنفس دور ExternalEvent)
- [ ] أوامر: عدّ واستخراج blocks/attributes، وإدراج blocks من CSV، وطبقات، وتصدير Excel

### المرحلة 4: Navisworks
- [ ] Clash Detective: تشغيل الـ tests وتقارير
- [ ] Viewpoints → صور / Flythrough / 360 (MP4 باستخدام ffmpeg)

### المرحلة 5: تحويله لمنتج
- [x] Setup.exe واحد (Inno Setup) بيتبني على GitHub Actions مع كل push، ويتنشر Release مع كل tag `v*`
- [x] الـ MCP server بقى exe (PyInstaller)، فالمستخدم مش محتاج Python
- [x] الـ installer بيوصّل Claude Desktop و Claude Code و Cursor و VS Code و Windsurf و Gemini CLI و LM Studio
- [x] وضع `--tools light` (حوالي 21 أداة للموديلات المحلية) ووضع `--read-only`
- [x] الأوامر الطويلة بترجع `job_id` (`revit_job_status`)، فبرامج الـ AI اللي بتقطع بعد دقيقة مش بتفشل
- [x] اختيار Revit معيّن لو فيه أكتر من واحد مفتوح (`revit_instances` / `revit_use_instance`)
- [x] استيراد كتالوج المورّد (Excel/CSV) بمعاينة الأول، والـ add-in بيقرأه من غير restart
- [x] فحص التحديثات لما تطلبه (`check_for_updates`)، و[دليل الاستخدام](docs/USER_GUIDE.md) و[الخصوصية](docs/PRIVACY.md)
- [x] مكتبة المستخدم: قواعد بيفتكرها الـ AI (عامة أو لمشروع)، وافتراضيات الحساب (والـ add-in بيقراها)، وأوامر محفوظة بتتشغل بالإسم، وتصدير/استيراد للفريق
- [x] البحث في الكود الكهربي من نسخة المستخدم (NEC وغيره)، بالبند والصفحة
- [x] زرار Code Search في Revit: بحث برقم البند أو الجدول أو بالكلام، والنتيجة بالصفحة المطبوعة، من غير AI
- [x] حسابات الـ NEC 2017: tray fill (392.22)، conduit fill (Chapter 9)، ampacity و derating (310.15(B)(16) / (B)(2)(a) / (B)(3)(a))، اختيار الموصل والبريكر، هبوط الجهد (Table 9)، الأرضي (250.122)
- [ ] جداول NEC 2023 لما توصل نسخة منها
- [ ] شهادة Code Signing، علشان رسالة Windows SmartScreen متظهرش (محتاج شراء)
- [x] كتالوج السويدي للـ Power Cables (حوالي 1970 كابل بالـ OD والوزن وكود السويدي)، والـ add-in والسيرفر الاتنين بيستخدموه
- [x] كتالوج السويدي للـ Fire Cables (حوالي 410 كابل: Fire Resistant و Fire Alarm وكابلات pairs/triples بشاشة)
- [ ] كتالوج السويدي لكابلات الـ control والداتا (CAT6 وغيره لسه قيمها تقريبية)
- [ ] تجربة Revit 2025 و 2026 و 2027 على جهاز حقيقي
- [ ] ترخيص (لو هتبيعه)

</div>
