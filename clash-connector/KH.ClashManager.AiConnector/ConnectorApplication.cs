using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using HandlerType = System.Action<Autodesk.Revit.UI.UIApplication, System.Collections.Generic.IDictionary<string, object>, System.Action<object>, System.Action<string>>;

namespace KH.ClashManager.AiConnector
{
    /// <summary>
    /// Waits until every add-in has started, then - only when BOTH KH Clash Manager and the KH BIM Tools
    /// add-in (KH.Revit) are loaded - registers the clash commands with the KH BIM Tools AI bridge.
    /// Either one missing: does nothing. Never fails Revit startup and never touches the model.
    /// </summary>
    public sealed class ConnectorApplication : IExternalApplication
    {
        const string BridgeAssembly = "KH.Revit";
        const string BridgeType = "KH.Revit.Extensions.ExternalCommands";
        const string ClashManagerAssembly = "KH.ClashManager.Revit2022";

        public static string Status { get; private set; } = "not started";
        UIControlledApplication _app;

        public Result OnStartup(UIControlledApplication application)
        {
            _app = application;
            AppDomain.CurrentDomain.AssemblyResolve += ResolveClashManager;
            application.ControlledApplication.ApplicationInitialized += OnInitialized;
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            AppDomain.CurrentDomain.AssemblyResolve -= ResolveClashManager;
            return Result.Succeeded;
        }

        void OnInitialized(object sender, ApplicationInitializedEventArgs e)
        {
            try
            {
                var loaded = AppDomain.CurrentDomain.GetAssemblies();
                var bridge = loaded.FirstOrDefault(a => a.GetName().Name == BridgeAssembly)?.GetType(BridgeType);
                if (bridge == null) { Status = "KH BIM Tools (KH.Revit) is not loaded"; return; }
                if (!loaded.Any(a => a.GetName().Name == ClashManagerAssembly)) { Status = "KH Clash Manager is not loaded"; return; }
                var version = bridge.GetField("ApiVersion")?.GetRawConstantValue();
                if (!(version is int v) || v != 1) { Status = "unsupported KH BIM Tools extension API " + version; return; }

                var withDescribe = bridge.GetMethod("Register", new[] { typeof(string), typeof(string), typeof(bool), typeof(string), typeof(Func<IDictionary<string, object>, string>), typeof(HandlerType) });
                var plain = bridge.GetMethod("Register", new[] { typeof(string), typeof(string), typeof(bool), typeof(string), typeof(HandlerType) });
                if (plain == null && withDescribe == null) { Status = "KH BIM Tools has no Register method"; return; }
                var writeExcel = bridge.GetMethod("WriteExcel", new[] { typeof(string), typeof(string), typeof(IList<string>), typeof(IEnumerable<IList<object>>) });
                if (writeExcel != null) SetExcelWriter(writeExcel);
                Status = "registered " + RegisterAll(withDescribe, plain) + " commands";
            }
            catch (Exception ex)
            {
                Status = "failed: " + ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                try { _app.ControlledApplication.ApplicationInitialized -= OnInitialized; } catch (Exception) { }
            }
        }

        /// <summary>Separate method: Clash Manager types are only loaded once we know it is there.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RegisterAll(MethodInfo withDescribe, MethodInfo plain)
        {
            var count = 0;
            foreach (var c in ClashCommands.All())
            {
                // A command that changes the model is only offered when the dialog can say exactly what changes.
                if (c.Modifies && withDescribe == null) continue;
                var ok = withDescribe != null
                    ? withDescribe.Invoke(null, new object[] { c.Name, c.Description, c.Modifies, "KH Clash Manager", c.Describe, c.Handler })
                    : plain.Invoke(null, new object[] { c.Name, c.Description, false, "KH Clash Manager", c.Handler });
                if (ok is bool b && b) count++;
            }
            return count;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void SetExcelWriter(MethodInfo m) =>
            ClashCommands.WriteExcel = (Func<string, string, IList<string>, IEnumerable<IList<object>>, string>)
                Delegate.CreateDelegate(typeof(Func<string, string, IList<string>, IEnumerable<IList<object>>, string>), m);

        /// <summary>Clash Manager is already loaded by its own add-in; hand that copy back instead of loading a second one.</summary>
        static Assembly ResolveClashManager(object sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name).Name;
            if (!name.StartsWith("KH.ClashManager.", StringComparison.Ordinal) || name == typeof(ConnectorApplication).Assembly.GetName().Name)
                return null;
            var already = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
            if (already != null) return already;
            var adapter = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == ClashManagerAssembly);
            var file = adapter == null ? null : Path.Combine(Path.GetDirectoryName(adapter.Location), name + ".dll");
            return file != null && File.Exists(file) ? Assembly.LoadFrom(file) : null;
        }
    }

    internal sealed class ClashCommand
    {
        public string Name;
        public string Description;
        /// <summary>True: writes to the model. KH BIM Tools asks the user first, showing <see cref="Describe"/>.</summary>
        public bool Modifies;
        public Func<IDictionary<string, object>, string> Describe;
        public Action<UIApplication, IDictionary<string, object>, Action<object>, Action<string>> Handler;
    }
}
