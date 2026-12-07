using System.Windows.Media;
using Autodesk.Revit.UI;
using KH.Revit.MyTools;
using KH.Revit.Util;

namespace KH.Revit.Ribbon
{
    public static class RibbonBuilder
    {
        public static void Build(UIControlledApplication app, string tab)
        {
            app.CreateRibbonTab(tab);

            var model = app.CreateRibbonPanel(tab, "Model");
            Add<QuickSyncCommand>(model, "Quick\nSync", "QS", Icons.Green,
                "Synchronize with Central in one click: comment, relinquish all, save local.");
            Add<ModelHealthCommand>(model, "Model\nHealth", "MH", Icons.Red,
                "Warnings, in-place families, CAD imports, unloaded links and views not on sheets.");

            var sizing = app.CreateRibbonPanel(tab, "Containment");
            Add<ContainmentSizerCommand>(sizing, "Containment\nSizer", "CS", Icons.Orange,
                "Select cable trays, trunking or conduits, enter the cables (or read KH_Cables), get the right size and apply it.");
            Add<SizeAllCommand>(sizing, "Size\nAll", "ALL", Icons.Orange,
                "Check every tray, trunking and conduit that has KH_Cables filled in, and fix the ones that are too small, in one go.");

            var data = app.CreateRibbonPanel(tab, "Data");
            Add<ViewTakeoffCommand>(data, "View\nTakeoff", "QT", Icons.Blue,
                "Quantity takeoff of everything visible in the active view, straight to Excel.");
            Add<ModelTakeoffCommand>(data, "Model\nTakeoff", "MT", Icons.Teal,
                "Quantity takeoff of the whole model and its loaded links, to Excel.");

            var ai = app.CreateRibbonPanel(tab, "AI");
            Add<ConnectionCommand>(ai, "Claude\nConnection", "AI", Icons.Purple,
                "Check that AI assistants can reach this Revit session.");

            var myTools = app.CreateRibbonPanel(tab, "My Tools");
            Add<ManageMyToolsCommand>(myTools, "Manage", "MY", Icons.Orange,
                "See and remove your own buttons. New ones are made by asking Claude to save a job you repeat.");
            MyToolsManager.Initialise(myTools);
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
