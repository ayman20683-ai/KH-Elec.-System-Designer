using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.UI;
using KH.Revit.Commands;
using KH.Revit.Util;
using Newtonsoft.Json;

namespace KH.Revit.MyTools
{
    /// <summary>
    /// Loads, saves and shows the user's own buttons on the "My Tools" panel.
    /// Revit needs a class per button, so a fixed set of slot classes
    /// (MyToolSlot00..MyToolSlot29) is mapped to the saved tools.
    /// </summary>
    public static class MyToolsManager
    {
        public const int MaxTools = 30;

        static RibbonPanel _panel;
        static readonly MyToolDefinition[] Slots = new MyToolDefinition[MaxTools];
        static readonly Dictionary<int, PushButton> Buttons = new Dictionary<int, PushButton>();

        public static void Initialise(RibbonPanel panel)
        {
            _panel = panel;
            foreach (var def in LoadAll().Take(MaxTools)) Show(def);
        }

        public static IEnumerable<MyToolDefinition> LoadAll()
        {
            foreach (var file in Directory.GetFiles(Paths.MyTools, "*.json").OrderBy(File.GetCreationTimeUtc))
            {
                MyToolDefinition def = null;
                try { def = JsonConvert.DeserializeObject<MyToolDefinition>(File.ReadAllText(file, Encoding.UTF8)); }
                catch (Exception e) { Log.Error("Bad My Tools file " + file, e); }
                if (def?.Id != null && def.Steps?.Count > 0) yield return def;
            }
        }

        public static IEnumerable<MyToolDefinition> Active => Slots.Where(s => s != null);

        /// <summary>Validate, save and put the button on the ribbon right away.</summary>
        public static MyToolDefinition Add(MyToolDefinition def)
        {
            if (string.IsNullOrWhiteSpace(def.Name)) throw new CommandException("A tool needs a name.");
            if (def.Steps == null || def.Steps.Count == 0) throw new CommandException("A tool needs at least one step.");
            foreach (var step in def.Steps)
            {
                var command = CommandRegistry.Get(step.Command); // throws for unknown commands
                // Another add-in's command that changes the model would be confirmed without its arguments: not allowed.
                if (command.IsExternal && command.Modifies)
                    throw new CommandException("'" + step.Command + "' changes the model from another add-in, so it cannot be a My Tools step. Read-only ones (e.g. clash_run, clash_export_excel) can.");
            }
            if (def.Steps.Any(s => s.Command.Equals("add_my_tool", StringComparison.OrdinalIgnoreCase)
                                   || s.Command.Equals("remove_my_tool", StringComparison.OrdinalIgnoreCase)))
                throw new CommandException("A tool cannot create or remove other tools.");

            var existing = Active.FirstOrDefault(t => t.Name.Equals(def.Name, StringComparison.OrdinalIgnoreCase));
            def.Id = existing?.Id ?? Guid.NewGuid().ToString("N").Substring(0, 12);
            if (existing == null && Active.Count() >= MaxTools)
                throw new CommandException("My Tools is full (" + MaxTools + " buttons). Remove one first.");
            if (string.IsNullOrWhiteSpace(def.IconText))
                def.IconText = new string(def.Name.Split(' ').Where(w => w.Length > 0).Take(2).Select(w => char.ToUpperInvariant(w[0])).ToArray());
            def.IconText = def.IconText.Length > 3 ? def.IconText.Substring(0, 3) : def.IconText;

            File.WriteAllText(FileFor(def.Id), JsonConvert.SerializeObject(def, Formatting.Indented), Encoding.UTF8);
            Show(def);
            return def;
        }

        public static bool Remove(string idOrName)
        {
            var def = Active.FirstOrDefault(t => t.Id == idOrName || t.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));
            if (def == null) return false;
            var slot = Array.IndexOf(Slots, def);
            Slots[slot] = null;
            if (Buttons.TryGetValue(slot, out var button)) button.Visible = false;
            var file = FileFor(def.Id);
            if (File.Exists(file)) File.Delete(file);
            return true;
        }

        public static MyToolDefinition ForSlot(int slot) => slot >= 0 && slot < MaxTools ? Slots[slot] : null;

        static string FileFor(string id) => Path.Combine(Paths.MyTools, id + ".json");

        static void Show(MyToolDefinition def)
        {
            var slot = Array.FindIndex(Slots, s => s?.Id == def.Id);
            if (slot < 0) slot = Array.IndexOf(Slots, null);
            if (slot < 0) return;
            Slots[slot] = def;
            if (_panel == null) return;

            var icon = Icons.Named(def.Color);
            if (!Buttons.TryGetValue(slot, out var button))
            {
                var data = new PushButtonData(
                    "KH_MyTool_" + slot.ToString("00"), def.Name,
                    typeof(MyToolSlotBase).Assembly.Location,
                    typeof(MyToolSlotBase).Namespace + ".MyToolSlot" + slot.ToString("00"));
                button = (PushButton)_panel.AddItem(data);
                Buttons[slot] = button;
            }
            button.ItemText = def.Name;
            button.ToolTip = string.IsNullOrWhiteSpace(def.Description) ? def.Name : def.Description;
            button.LongDescription = "Steps: " + string.Join(" → ", def.Steps.Select(s => s.Command));
            button.LargeImage = Icons.Tile(def.IconText, icon, 32);
            button.Image = Icons.Tile(def.IconText, icon, 16);
            button.Visible = true;
        }
    }
}
