using System;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using KH.Revit.Commands;
using KH.Revit.Ribbon;
using Newtonsoft.Json.Linq;

namespace KH.Revit.MyTools
{
    /// <summary>Runs the saved steps of one My Tools button. No AI needed.</summary>
    public abstract class MyToolSlotBase : IExternalCommand
    {
        protected abstract int Slot { get; }

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var def = MyToolsManager.ForSlot(Slot);
            if (def == null)
            {
                TaskDialog.Show("KH Elec.", "This button was removed.");
                return Result.Cancelled;
            }

            var uiapp = data.Application;
            var commands = def.Steps.Select(s => CommandRegistry.Get(s.Command)).ToList();
            var ctx = new CommandContext { UiApp = uiapp, Args = new JObject(), Origin = Origin.User };
            if (!CommandRegistry.Confirm(ctx, commands)) return Result.Cancelled;

            object last = null;
            try
            {
                foreach (var step in def.Steps)
                    last = CommandRegistry.Run(uiapp, step.Command, (JObject)step.Args?.DeepClone() ?? new JObject(), Origin.User, alreadyConfirmed: true);
            }
            catch (CommandException e)
            {
                TaskDialog.Show(def.Name, e.Message);
                return Result.Failed;
            }
            catch (Exception e)
            {
                Util.Log.Error("My Tools '" + def.Name + "' failed", e);
                TaskDialog.Show(def.Name, "Revit reported an error, nothing more was changed:\n" + e.Message);
                return Result.Failed;
            }
            ResultDialog.Show(def.Name, last);
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot00 : MyToolSlotBase { protected override int Slot => 0; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot01 : MyToolSlotBase { protected override int Slot => 1; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot02 : MyToolSlotBase { protected override int Slot => 2; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot03 : MyToolSlotBase { protected override int Slot => 3; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot04 : MyToolSlotBase { protected override int Slot => 4; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot05 : MyToolSlotBase { protected override int Slot => 5; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot06 : MyToolSlotBase { protected override int Slot => 6; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot07 : MyToolSlotBase { protected override int Slot => 7; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot08 : MyToolSlotBase { protected override int Slot => 8; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot09 : MyToolSlotBase { protected override int Slot => 9; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot10 : MyToolSlotBase { protected override int Slot => 10; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot11 : MyToolSlotBase { protected override int Slot => 11; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot12 : MyToolSlotBase { protected override int Slot => 12; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot13 : MyToolSlotBase { protected override int Slot => 13; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot14 : MyToolSlotBase { protected override int Slot => 14; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot15 : MyToolSlotBase { protected override int Slot => 15; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot16 : MyToolSlotBase { protected override int Slot => 16; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot17 : MyToolSlotBase { protected override int Slot => 17; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot18 : MyToolSlotBase { protected override int Slot => 18; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot19 : MyToolSlotBase { protected override int Slot => 19; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot20 : MyToolSlotBase { protected override int Slot => 20; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot21 : MyToolSlotBase { protected override int Slot => 21; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot22 : MyToolSlotBase { protected override int Slot => 22; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot23 : MyToolSlotBase { protected override int Slot => 23; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot24 : MyToolSlotBase { protected override int Slot => 24; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot25 : MyToolSlotBase { protected override int Slot => 25; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot26 : MyToolSlotBase { protected override int Slot => 26; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot27 : MyToolSlotBase { protected override int Slot => 27; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot28 : MyToolSlotBase { protected override int Slot => 28; }
    [Transaction(TransactionMode.Manual)] public sealed class MyToolSlot29 : MyToolSlotBase { protected override int Slot => 29; }
}
