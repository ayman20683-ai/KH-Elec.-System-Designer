using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
                TaskDialog.Show("KH BIM Tools", "This button was removed.");
                return Result.Cancelled;
            }
            if (!MyToolRun.TryStart(def))
            {
                TaskDialog.Show(def.Name, "This button is still running (e.g. a clash run). Wait for its result first.");
                return Result.Cancelled;
            }

            var uiapp = data.Application;
            var commands = def.Steps.Select(s => CommandRegistry.Get(s.Command)).ToList();
            var ctx = new CommandContext { UiApp = uiapp, Args = new JObject(), Origin = Origin.User };
            if (!CommandRegistry.Confirm(ctx, commands)) { MyToolRun.End(def); return Result.Cancelled; }

            return MyToolRun.Continue(uiapp, def, 0, null) ? Result.Succeeded : Result.Failed;
        }
    }

    /// <summary>
    /// Runs a tool's steps in order on Revit's main thread. A step from another add-in (e.g. clash_run) may finish later,
    /// from its own ExternalEvent; then Execute returns at once (Revit must be free for that work) and the next steps run on
    /// the main thread through <see cref="App.Dispatcher"/> when the result arrives.
    /// </summary>
    internal static class MyToolRun
    {
        static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(14);
        static readonly HashSet<string> Running = new HashSet<string>();

        public static bool TryStart(MyToolDefinition def) { lock (Running) return Running.Add(def.Id); }

        public static void End(MyToolDefinition def) { lock (Running) Running.Remove(def.Id); }

        /// <summary>Runs from step <paramref name="index"/>. False when a step failed (already reported to the user).</summary>
        public static bool Continue(UIApplication uiapp, MyToolDefinition def, int index, object last)
        {
            for (var i = index; i < def.Steps.Count; i++)
            {
                var step = def.Steps[i];
                object result;
                try
                {
                    result = CommandRegistry.Run(uiapp, step.Command, (JObject)step.Args?.DeepClone() ?? new JObject(), Origin.User, alreadyConfirmed: true);
                }
                catch (Exception e) { Fail(def, e); return false; }

                if (result is Task<object> later)
                {
                    if (App.Dispatcher == null) { Fail(def, new InvalidOperationException("KH BIM Tools could not start its main-thread runner.")); return false; }
                    var next = i + 1;
                    Task.Run(async () =>
                    {
                        var finished = await Task.WhenAny(later, Task.Delay(StepTimeout)).ConfigureAwait(false);
                        try
                        {
                            await App.Dispatcher.InvokeAsync(app =>
                            {
                                if (finished != later) Fail(def, new TimeoutException("'" + step.Command + "' is still running after " + StepTimeout.TotalMinutes + " minutes. The other steps were not run."));
                                else if (later.IsFaulted) Fail(def, later.Exception?.GetBaseException() ?? new Exception("The step failed."));
                                else if (later.IsCanceled) Fail(def, new CommandException("'" + step.Command + "' was cancelled. The other steps were not run."));
                                else Continue(app, def, next, later.Result);
                                return null;
                            }, TimeSpan.FromMinutes(10)).ConfigureAwait(false);
                        }
                        catch (Exception e)
                        {
                            // Revit stayed busy: the rest is not run later by surprise.
                            Util.Log.Error("My Tools '" + def.Name + "' could not continue after " + step.Command, e);
                            End(def);
                        }
                    });
                    return true;   // Execute returns now; the result dialog comes when the work is done
                }
                last = result;
            }

            End(def);
            ResultDialog.Show(def.Name, last);
            return true;
        }

        static void Fail(MyToolDefinition def, Exception e)
        {
            End(def);
            if (e is CommandException || e is TimeoutException)
            {
                TaskDialog.Show(def.Name, e.Message);
                return;
            }
            Util.Log.Error("My Tools '" + def.Name + "' failed", e);
            TaskDialog.Show(def.Name, "Revit reported an error, nothing more was changed:\n" + e.Message);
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
