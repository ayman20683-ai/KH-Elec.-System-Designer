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
        // KH Clash Manager (and other KH add-ins) put their panels on this tab when it exists.
        public const string TabName = "KH BIM Tools";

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
                RibbonBuilder.Build(app, TabName);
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
