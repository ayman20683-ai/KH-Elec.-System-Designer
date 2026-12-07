using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KH.Revit.MyTools
{
    /// <summary>
    /// A user-made button: a named list of commands. Saved as JSON in
    /// %LOCALAPPDATA%\KH-Elec\mytools so it survives updates and restarts.
    /// </summary>
    public sealed class MyToolDefinition
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("description")] public string Description { get; set; }

        /// <summary>1-3 characters drawn on the button, e.g. "QT".</summary>
        [JsonProperty("icon_text")] public string IconText { get; set; }

        /// <summary>blue, green, orange, purple, red or teal.</summary>
        [JsonProperty("color")] public string Color { get; set; }

        [JsonProperty("steps")] public List<MyToolStep> Steps { get; set; } = new List<MyToolStep>();
    }

    public sealed class MyToolStep
    {
        [JsonProperty("command")] public string Command { get; set; }
        [JsonProperty("args")] public JObject Args { get; set; } = new JObject();
    }
}
