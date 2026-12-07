using System;
using Autodesk.Revit.UI;
using KH.Revit.Bridge;
using KH.Revit.MyTools;
using KH.Revit.Ribbon;
using KH.Revit.Util;

namespace KH.Revit
{
    /// <summary>Revit entry point: builds the "KH Elec." tab and starts the AI bridge.</summary>
    public sealed class App : IExternalApplication
    {
        public const string TabName = "KH Elec.";

        public static BridgeServer Bridge { get; private set; }

        public Result OnStartup(UIControlledApplication app)
        {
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
                Bridge = new BridgeServer(new RevitDispatcher(), app.ControlledApplication.VersionNumber);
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
