using System;
using Autodesk.Revit.UI;
using KH.Revit.Bridge;
using KH.Revit.MyTools;
using KH.Revit.Ribbon;
using KH.Revit.Util;

namespace KH.Revit
{
    /// <summary>Revit entry point: builds the "KH BIM Tools" tab and starts the AI bridge.</summary>
    public sealed class App : IExternalApplication
    {
        /// <summary>The user's KH BIM Tools add-in tab (KH Clash Manager joins it too): our panels go there when it exists.</summary>
        public const string SharedTabName = "KH BIM Tools";
        /// <summary>Our own tab, used when KH BIM Tools is not installed (or loads after us). We never create the shared tab.</summary>
        public const string OwnTabName = "KH Elec.";
        /// <summary>The tab our panels are on in this Revit session.</summary>
        public static string TabName { get; private set; } = OwnTabName;

        public static BridgeServer Bridge { get; private set; }

        /// <summary>Runs work on Revit's main thread from anywhere (AI bridge, My Tools steps that finish later).</summary>
        public static RevitDispatcher Dispatcher { get; private set; }

        public Result OnStartup(UIControlledApplication app)
        {
            try
            {
                Dispatcher = new RevitDispatcher();
            }
            catch (Exception e)
            {
                Log.Error("Dispatcher failed", e);
            }

            try
            {
                TabName = RibbonBuilder.Build(app, SharedTabName, OwnTabName);
                Log.Info("Ribbon panels on tab '" + TabName + "'");
            }
            catch (Exception e)
            {
                Log.Error("Ribbon failed", e);
            }

            try
            {
                Bridge = new BridgeServer(Dispatcher ?? throw new InvalidOperationException("no dispatcher"), app.ControlledApplication.VersionNumber);
                Bridge.Start();
            }
            catch (Exception e)
            {
                // The ribbon still works without the AI bridge.
                Log.Error("AI bridge did not start", e);
            }
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication app)
        {
            Bridge?.Dispose();
            return Result.Succeeded;
        }
    }
}
