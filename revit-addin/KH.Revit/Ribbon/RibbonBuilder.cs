using System.Windows.Media;
using Autodesk.Revit.UI;
using KH.Revit.MyTools;
using KH.Revit.Util;

namespace KH.Revit.Ribbon
{
    public static class RibbonBuilder
    {
        /// <summary>
        /// Puts the panels on the user's existing "KH BIM Tools" tab when another KH add-in already made it (KH BIM Tools,
        /// where KH Clash Manager also sits), otherwise on our own "KH Elec." tab. It never creates "KH BIM Tools": that tab
        /// belongs to the KH BIM Tools add-in, and Revit refuses a second tab with the same name. Returns the tab used.
        /// </summary>
        public static string Build(UIControlledApplication app, string preferredTab, string ownTab)
        {
            var tab = TabExists(app, preferredTab) ? preferredTab : ownTab;
            if (!TabExists(app, tab)) app.CreateRibbonTab(tab);
            Build(app, tab);
            return tab;
        }

        static bool TabExists(UIControlledApplication app, string tab)
        {
            try { app.GetRibbonPanels(tab); return true; }   // throws when the tab does not exist
            catch (System.Exception) { return false; }
        }

        static void Build(UIControlledApplication app, string tab)
        {

            var model = Panel(app, tab, "Model");
            Add<QuickSyncCommand>(model, "Quick\nSync", "QS", Icons.Green,
                "Synchronize with Central in one click: comment, relinquish all, save local.");
            Add<ModelHealthCommand>(model, "Model\nHealth", "MH", Icons.Red,
                "Warnings, in-place families, CAD imports, unloaded links and views not on sheets.");

            var sizing = Panel(app, tab, "Containment");
            Add<ContainmentSizerCommand>(sizing, "Containment\nSizer", "CS", Icons.Orange,
                "Select cable trays, trunking or conduits, enter the cables (or read KH_Cables), get the right size and apply it.");
            Add<SizeAllCommand>(sizing, "Size\nAll", "ALL", Icons.Orange,
                "Check every tray, trunking and conduit that has KH_Cables filled in, and fix the ones that are too small, in one go.");

            var supports = Panel(app, tab, "Supports");
            Add<SupportsCommand>(supports, "MEP\nSupports", "SUP", Icons.Teal,
                "Place hangers along ducts, pipes, cable trays and conduits at your spacing rules, with rod lengths up to the slab or beam above; replace, delete, export to Excel.");

            var data = Panel(app, tab, "Data");
            Add<ViewTakeoffCommand>(data, "View\nTakeoff", "QT", Icons.Blue,
                "Quantity takeoff of everything visible in the active view, straight to Excel.");
            Add<ModelTakeoffCommand>(data, "Model\nTakeoff", "MT", Icons.Teal,
                "Quantity takeoff of the whole model and its loaded links, to Excel.");

            var codes = Panel(app, tab, "Codes");
            Add<Codes.CodeSearchCommand>(codes, "Code\nSearch", "NEC", Icons.Blue,
                "Search your own copy of the NEC (or any imported code) by section number or words; shows the part with its page.");

            var ai = Panel(app, tab, "AI");
            Add<ConnectionCommand>(ai, "Claude\nConnection", "AI", Icons.Purple,
                "Check that AI assistants can reach this Revit session.");

            var myTools = Panel(app, tab, "My Tools");
            Add<ManageMyToolsCommand>(myTools, "Manage", "MY", Icons.Orange,
                "See and remove your own buttons. New ones are made by asking Claude to save a job you repeat.");
            MyToolsManager.Initialise(myTools);
        }

        /// <summary>Our panel; if another add-in on a shared tab already has a panel with that name, ours gets a "KH " prefix.</summary>
        static RibbonPanel Panel(UIControlledApplication app, string tab, string name)
        {
            try { return app.CreateRibbonPanel(tab, name); }
            catch (System.ArgumentException) { return app.CreateRibbonPanel(tab, "KH " + name); }
        }

        static void Add<T>(RibbonPanel panel, string text, string iconText, Color color, string tooltip) where T : IExternalCommand
        {
            var data = new PushButtonData("KH_" + typeof(T).Name, text, typeof(T).Assembly.Location, typeof(T).FullName)
            {
                ToolTip = tooltip,
                LargeImage = Icons.Tile(iconText, color, 32),
                Image = Icons.Tile(iconText, color, 16),
            };
            panel.AddItem(data);
        }
    }
}
