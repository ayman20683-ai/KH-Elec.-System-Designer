# PyInstaller spec: builds a self-contained kh-elec-mcp folder (no Python needed on the user's PC).
#   pip install . pyinstaller
#   pyinstaller packaging/kh-elec-mcp.spec --noconfirm --distpath dist --workpath build
from PyInstaller.utils.hooks import collect_all, collect_data_files, collect_submodules

datas = collect_data_files("kh_elec_mcp")          # data/*.json (cables, containment)
hiddenimports = collect_submodules("kh_elec_mcp")
binaries = []
# mcp.cli needs typer (dev tooling, not used by the server): leave it out.
hiddenimports += collect_submodules("mcp", filter=lambda n: not n.startswith("mcp.cli"))
datas += collect_data_files("mcp")
for pkg in ("pydantic", "pydantic_core", "uvicorn", "starlette", "sse_starlette", "anyio", "openpyxl", "pypdf"):
    try:
        d, b, h = collect_all(pkg)
    except Exception:
        continue
    datas += d
    binaries += b
    hiddenimports += h

a = Analysis(
    ["entry.py"],
    pathex=[],
    binaries=binaries,
    datas=datas,
    hiddenimports=hiddenimports,
    excludes=["tkinter", "matplotlib", "numpy", "PIL", "pytest"],
    noarchive=False,
)
pyz = PYZ(a.pure)
exe = EXE(
    pyz,
    a.scripts,
    [],
    exclude_binaries=True,
    name="kh-elec-mcp",
    console=True,           # stdio server: must be a console program
    upx=False,
)
coll = COLLECT(exe, a.binaries, a.datas, strip=False, upx=False, name="kh-elec-mcp")
