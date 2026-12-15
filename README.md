# KH Elec. System Designer v2.0 🚀
**The Ultimate BIM Tool for Professional Cable Management & MEP Coordination.**

![Version](https://img.shields.io/badge/Version-2.0.0-green)
![Platform](https://img.shields.io/badge/Platform-Revit%20%7C%20Windows-blue)
![Language](https://img.shields.io/badge/Language-C%23%20%7C%20Dynamo-gold)

---

## 🌟 Overview
**KH Elec. System Designer** is a powerful automation tool designed to streamline the electrical design process for MEP engineers and BIM modelers. It eliminates manual calculations and ensures accuracy by integrating international standards and local supplier data directly into your workflow.

---

## ✨ Key Features
* **⚡ Elsewedy Electric Integration:** Direct access to the 2026 Elsewedy Cable Catalog with automatic Outside Diameter (OD) retrieval.
* **🤖 Smart Auto-Sizing:** Automatically selects the optimal size for Trays, Trunking, and Conduits based on the calculated Fill Ratio.
* **📏 Advanced Grouping Logic:** Support for **Touching** and **Spaced** formations with high precision.
* **🛠️ Multi-System Support:** Dedicated modules for:
    * **Cable Trays:** Dynamic width and depth calculations.
    * **Trunking:** Specialized 40% Fill Factor logic for LC and Signal systems.
    * **Conduits:** Standard trade size (Ø) selection.
* **📊 One-Click Export:** Generate professional Excel reports ready for technical submittals.
* **🔩 MEP Supports:** Hangers and trapezes along ducts, pipes, cable trays and conduits at spacing rules per system and size (conduits per NEC 2017; tray, duct and pipe spacing are editable project defaults), rod lengths to the slab or beam above (links included), replace / delete, Excel schedule. Wall brackets, floor stands and frames, multi-tier supports, shared trapezes for pipe groups (insulated / lined clamps), soffit straps for conduits, riser supports on every slab and on walls between floors. Conduit groups share one multi-tier trapeze per station (coincident runs reported); a validation report (Severity | Rule | IDs | Message, Excel) blocks placing while it has an Error; engineering limits are per-project rules. Floor or ceiling by max_leg / max_rod (an Error when neither fits), pipe supports by DN and insulation from an editable table, pipes on floor frames clamped on top; stacked trays / ducts as one CT-04 / MS-02 / MS-04 with a tier count, mixed services side by side on MS-01, a reason on every support, long wall arms flagged; sway bracing (SB-01 / SB-02) and fixings by structure (concrete, steel, metal deck) in the BOQ; run data on every support; a model check of the placed supports. Builds the 71 KH support families (trays, pipes, ducts, conduits, multi-service, equipment, seismic bracing, fixings) as parametric Revit families with schedulable shared parameters; clamp sizes and product names from the fischer System Catalogue 2023.

---

## 📸 Screenshots
*<img width="639" height="1003" alt="Screenshot 2026-05-08 205623" src="https://github.com/user-attachments/assets/c7c19e3c-0d10-43f9-9c7b-bc181b17815e" />
<img width="643" height="1011" alt="Screenshot 2026-05-08 205514" src="https://github.com/user-attachments/assets/729d43e1-9fcf-48c6-ae22-3e621fd4bf97" />
<img width="956" height="360" alt="Screenshot 2026-05-08 205423" src="https://github.com/user-attachments/assets/e2b05f08-c217-479d-b3c8-4658cbdc2145" />
<img width="648" height="1008" alt="Screenshot 2026-05-08 205308" src="https://github.com/user-attachments/assets/7779e409-ed5c-4d13-9c61-f4846431ee09" />
<img width="643" height="1009" alt="Screenshot 2026-05-08 205158" src="https://github.com/user-attachments/assets/10772cc0-8fc1-4f2d-9ff3-4b2f48fa2fa1" />
<img width="648" height="1009" alt="Screenshot 2026-05-08 205118" src="https://github.com/user-attachments/assets/fdab686e-9330-477e-aa32-e8c237bd7648" />
)*

---

## 🚀 How to Install
1.  Go to the [Releases](https://github.com/ayman20683-ai) page.
2.  Download the latest `KH ELEC. SYSTEM DESIGNER V2.0.rar`.
3.  Extract the folder and run `KH ELEC. SYSTEM DESIGNER V2.0.exe`.


---

## 📖 How to Use
1.  **Select Tab:** Choose between General, Elsewedy, 
2.  **Input Data:** Enter cable diameters, quantities, and grouping factors.
3.  **Mode Selection:** Toggle between **AUTO** for smart sizing or **MANUAL** for custom control.
4.  **Export:** Click the "Export to Excel" button to save your report.

---

## 👤 Author
**AYMAN KHALIFA**
*Senior BIM Modeler & MEP Coordinator*
* [LinkedIn Profile](https://www.linkedin.com/in/aymanabdelsamee)
* Email: AYMAN20683@GMAIL.COM.com

---

## 📄 License
This project is for professional engineering use. Please contact the author for full license details or commercial use.

---
*Developed with ❤️ to empower the MEP Engineering Community.*

---

## 🤖 AI Integration
- [`revit-addin/`](revit-addin/): Revit add-in (**KH Elec.** panels: on the KH BIM Tools tab when that add-in is installed, else their own tab) (Quick Sync, Model Health, Containment Sizer, Takeoff to Excel, My Tools) and a secure local bridge for AI.
- [`clash-connector/`](clash-connector/): connects **KH Clash Manager** to the AI: run clash tests, review saved / Navisworks clashes, zoom to them, all by chat. KH Clash Manager itself is unchanged.
- [`mcp-server/`](mcp-server/): MCP server that gives any AI model (Claude, ChatGPT, Gemini, Ollama, …) the sizing engine and the live Revit model.
- [`installer/`](installer/): per-user install, no admin rights; connects Claude automatically.

### Install the AI tools (one Setup.exe)
1. Download `KHElec_<version>_Setup.exe` from **Releases** (or, for a test build: **Actions → build-and-release → latest run → Artifacts**).
2. Run it (no administrator rights). It installs the Revit add-in for every Revit 2024–2027 found, the KH Clash Manager connector where KH Clash Manager is installed, and the MCP server as a standalone program (**no Python needed**).
3. It connects the AI apps it finds: Claude Desktop, Claude Code, Cursor, VS Code (Copilot agent mode), Windsurf, Gemini CLI, LM Studio. Restart them after installing.
4. Uninstall from Windows *Settings → Apps* (My Tools and exports are kept).

The installer is not code-signed yet, so Windows SmartScreen may say "Windows protected your PC": click *More info → Run anyway*.
Developers can still build and install from source with `installer\build.ps1` + `installer\install.cmd`.
Every push builds it in GitHub Actions; pushing a tag `v1.2.3` publishes a Release.

📘 [User guide (Arabic)](docs/USER_GUIDE.md) · 🔒 [Privacy and data](docs/PRIVACY.md)
- [`ROADMAP.md`](ROADMAP.md): what's next (AutoCAD / Civil 3D, Navisworks).
