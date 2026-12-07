using System;
using System.IO;

namespace KH.Revit.Util
{
    /// <summary>Per-user folders. Nothing needs administrator rights.</summary>
    public static class Paths
    {
        public static string Root => Ensure(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KH-Elec"));

        /// <summary>One JSON file per running Revit; the MCP server reads these to connect.</summary>
        public static string Instances => Ensure(Path.Combine(Root, "instances"));

        /// <summary>User-made "My Tools" buttons (one JSON file each).</summary>
        public static string MyTools => Ensure(Path.Combine(Root, "mytools"));

        public static string Logs => Ensure(Path.Combine(Root, "logs"));

        public static string Exports => Ensure(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KH-Elec", "Exports"));

        static string Ensure(string dir)
        {
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>A file name that is safe to create inside one of our folders.</summary>
        public static string SafeFileName(string name, string extension)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().Trim('.');
            if (string.IsNullOrEmpty(name)) name = "export";
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name += extension;
            return name;
        }
    }
}
