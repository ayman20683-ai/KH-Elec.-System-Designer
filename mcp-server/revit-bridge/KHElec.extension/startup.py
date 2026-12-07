# -*- coding: utf-8 -*-
"""KH Elec. Revit bridge for the MCP server.

pyRevit loads this file when Revit starts and registers HTTP routes on the
pyRevit Routes server (default http://127.0.0.1:48884/kh-elec/...).
Handlers that take a `doc` argument run on Revit's main thread, so the
Revit API is safe to call there.

Works on IronPython 2.7 and CPython 3 engines (no f-strings on purpose).
"""
from pyrevit import routes, DB

api = routes.API("kh-elec")

FT_TO_MM = 304.8

CATEGORIES = {
    "cable_trays": DB.BuiltInCategory.OST_CableTray,
    "conduits": DB.BuiltInCategory.OST_Conduit,
}


def _mm(param):
    if param is None or not param.HasValue:
        return None
    return round(param.AsDouble() * FT_TO_MM, 1)


def _eid(value):
    return DB.ElementId(int(value))


def _id_value(eid):
    # Revit 2024+ uses .Value; older versions use .IntegerValue
    return eid.Value if hasattr(eid, "Value") else eid.IntegerValue


def _error(message, status=400):
    return routes.make_response(data={"error": message}, status=status)


@api.route("/status", methods=["GET"])
def status(doc):
    return {
        "ok": True,
        "document": doc.Title,
        "path": doc.PathName,
        "revit_version": doc.Application.VersionNumber,
        "units_returned": "mm",
    }


@api.route("/containment/<category>", methods=["GET"])
def list_containment(request, doc, category):
    bic = CATEGORIES.get(category)
    if bic is None:
        return _error("category must be one of: " + ", ".join(CATEGORIES))
    level_filter = (request.params or {}).get("level")
    elements = (
        DB.FilteredElementCollector(doc)
        .OfCategory(bic)
        .WhereElementIsNotElementType()
        .ToElements()
    )
    out = []
    for el in elements:
        level = getattr(el, "ReferenceLevel", None)
        level_name = level.Name if level else None
        if level_filter and level_name != level_filter:
            continue
        el_type = doc.GetElement(el.GetTypeId())
        item = {
            "id": _id_value(el.Id),
            "type": DB.Element.Name.GetValue(el_type) if el_type else None,
            "level": level_name,
            "length_mm": _mm(el.get_Parameter(DB.BuiltInParameter.CURVE_ELEM_LENGTH)),
        }
        comments = el.get_Parameter(DB.BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)
        item["comments"] = comments.AsString() if comments else None
        if category == "cable_trays":
            item["width_mm"] = _mm(el.get_Parameter(DB.BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM))
            item["height_mm"] = _mm(el.get_Parameter(DB.BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM))
        else:
            item["diameter_mm"] = _mm(el.get_Parameter(DB.BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM))
        out.append(item)
    return {"category": category, "count": len(out), "elements": out}


@api.route("/size", methods=["POST"])
def set_size(request, doc):
    data = request.data or {}
    ids = data.get("element_ids") or []
    width = data.get("width_mm")
    height = data.get("height_mm")
    if not ids or not width:
        return _error("element_ids and width_mm are required")
    done, failed = [], []
    t = DB.Transaction(doc, "KH Elec - Set containment size")
    t.Start()
    try:
        for raw in ids:
            el = doc.GetElement(_eid(raw))
            if el is None:
                failed.append({"id": raw, "reason": "not found"})
                continue
            cat = _id_value(el.Category.Id) if el.Category else None
            if cat == int(DB.BuiltInCategory.OST_CableTray):
                el.get_Parameter(DB.BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM).Set(width / FT_TO_MM)
                if height:
                    el.get_Parameter(DB.BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM).Set(height / FT_TO_MM)
            elif cat == int(DB.BuiltInCategory.OST_Conduit):
                el.get_Parameter(DB.BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM).Set(width / FT_TO_MM)
            else:
                failed.append({"id": raw, "reason": "not a cable tray or conduit"})
                continue
            done.append(raw)
        t.Commit()
    except Exception as e:  # roll back everything on any Revit error
        t.RollBack()
        return _error("Revit rejected the change, nothing was modified: " + str(e), 500)
    return {"updated": done, "failed": failed}


@api.route("/parameters", methods=["POST"])
def set_parameter(request, doc):
    data = request.data or {}
    ids = data.get("element_ids") or []
    name = data.get("name")
    value = data.get("value")
    if not ids or not name:
        return _error("element_ids and name are required")
    done, failed = [], []
    t = DB.Transaction(doc, "KH Elec - Set parameter " + name)
    t.Start()
    try:
        for raw in ids:
            el = doc.GetElement(_eid(raw))
            param = el.LookupParameter(name) if el else None
            if param is None or param.IsReadOnly:
                failed.append({"id": raw, "reason": "parameter missing or read-only"})
                continue
            st = param.StorageType
            if st == DB.StorageType.String:
                ok = param.Set(str(value))
            elif st == DB.StorageType.Integer:
                ok = param.Set(int(value))
            elif st == DB.StorageType.Double:
                # value is interpreted in the project's display units (e.g. "150" mm)
                ok = param.SetValueString(str(value))
            else:
                ok = False
            (done if ok else failed).append(raw if ok else {"id": raw, "reason": "Revit refused value"})
        t.Commit()
    except Exception as e:
        t.RollBack()
        return _error("Revit rejected the change, nothing was modified: " + str(e), 500)
    return {"updated": done, "failed": failed}
