using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using KH.Revit.Util;

namespace KH.Revit.Commands
{
    /// <summary>
    /// Commands that change the model. Each one runs in a single transaction
    /// (one Ctrl+Z undoes it) and the user confirms it in Revit first.
    /// </summary>
    public static class EditCommands
    {
        public static void Register()
        {
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "set_parameter",
                Description = "Set a parameter on elements (args: element_ids, name, value). Numbers use project display units.",
                Modifies = true,
                Describe = c => "Set '" + c.Str("name") + "' = '" + c.Str("value") + "' on " + c.Ids().Count + " element(s)",
                Run = SetParameter,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "set_containment_size",
                Description = "Resize cable trays (width_mm, height_mm) or conduits (diameter = width_mm) (args: element_ids, width_mm, height_mm?).",
                Modifies = true,
                Describe = c => "Resize " + c.Ids().Count + " cable tray/conduit element(s) to " + c.Double("width_mm") + (c.Double("height_mm") != null ? " x " + c.Double("height_mm") : "") + " mm",
                Run = SetContainmentSize,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "sync_with_central",
                Description = "Synchronize with Central: comment, relinquish everything, optional compact (args: comment?, compact?).",
                Modifies = true,
                Describe = c => "Synchronize with Central" + (c.Bool("compact") ? " and compact" : "") + ", relinquishing all elements and worksets",
                Run = Sync,
            });
        }

        internal static T InTransaction<T>(Document doc, string name, Func<T> work)
        {
            using (var t = new Transaction(doc, "KH Elec. - " + name))
            {
                t.Start();
                try
                {
                    var result = work();
                    t.Commit();
                    return result;
                }
                catch
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    throw;
                }
            }
        }

        static object SetParameter(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var name = ctx.RequireStr("name");
            var value = ctx.Str("value") ?? "";
            var updated = new List<long>();
            var failed = new List<object>();

            InTransaction(doc, "Set " + name, () =>
            {
                foreach (var id in ctx.Ids())
                {
                    var e = doc.GetElement(RevitUtil.ToId(id));
                    var p = e?.LookupParameter(name);
                    if (p == null) { failed.Add(new { id, reason = e == null ? "element not found" : "no instance parameter '" + name + "'" }); continue; }
                    if (p.IsReadOnly) { failed.Add(new { id, reason = "parameter is read-only" }); continue; }

                    bool ok;
                    switch (p.StorageType)
                    {
                        case StorageType.String: ok = p.Set(value); break;
                        case StorageType.Integer:
                            ok = int.TryParse(value, out var i) ? p.Set(i) : p.SetValueString(value);
                            break;
                        case StorageType.Double: ok = p.SetValueString(value); break;
                        default: ok = false; break;
                    }
                    if (ok) updated.Add(id);
                    else failed.Add(new { id, reason = "Revit refused the value" });
                }
                return 0;
            });
            return new { updated = updated.Count, failed };
        }

        static object SetContainmentSize(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var width = ctx.Double("width_mm") ?? throw new CommandException("'width_mm' is required.");
            var height = ctx.Double("height_mm");
            var trayId = Category.GetCategory(doc, BuiltInCategory.OST_CableTray)?.Id;
            var conduitId = Category.GetCategory(doc, BuiltInCategory.OST_Conduit)?.Id;
            double Ft(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);

            var updated = new List<long>();
            var failed = new List<object>();
            InTransaction(doc, "Set containment size", () =>
            {
                foreach (var id in ctx.Ids())
                {
                    var e = doc.GetElement(RevitUtil.ToId(id));
                    if (e?.Category == null) { failed.Add(new { id, reason = "element not found" }); continue; }
                    if (trayId != null && e.Category.Id == trayId)
                    {
                        e.get_Parameter(BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM).Set(Ft(width));
                        if (height != null) e.get_Parameter(BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM).Set(Ft(height.Value));
                    }
                    else if (conduitId != null && e.Category.Id == conduitId)
                    {
                        e.get_Parameter(BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM).Set(Ft(width));
                    }
                    else { failed.Add(new { id, reason = "not a cable tray or conduit" }); continue; }
                    updated.Add(id);
                }
                return 0;
            });
            return new { updated = updated.Count, failed };
        }

        static object Sync(CommandContext ctx)
        {
            var doc = ctx.Doc;
            if (!doc.IsWorkshared) throw new CommandException("This model is not workshared, so there is no Central to sync with.");
            if (doc.IsDetached) throw new CommandException("This model is detached from Central.");

            var comment = ctx.Str("comment") ?? "Sync by KH Elec. " + DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            var options = new SynchronizeWithCentralOptions
            {
                Comment = comment,
                Compact = ctx.Bool("compact"),
                SaveLocalBefore = true,
                SaveLocalAfter = true,
            };
            options.SetRelinquishOptions(new RelinquishOptions(true));
            var started = DateTime.Now;
            doc.SynchronizeWithCentral(new TransactWithCentralOptions(), options);
            return new { synced = true, comment, compacted = options.Compact, seconds = Math.Round((DateTime.Now - started).TotalSeconds, 1) };
        }
    }
}
