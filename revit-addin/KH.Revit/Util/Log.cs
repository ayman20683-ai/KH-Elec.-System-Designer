using System;
using System.IO;

namespace KH.Revit.Util
{
    public static class Log
    {
        static readonly object Gate = new object();

        public static void Info(string message) => Write("INFO", message);
        public static void Error(string message, Exception e = null) => Write("ERROR", message + (e == null ? "" : " :: " + e));

        static void Write(string level, string message)
        {
            try
            {
                lock (Gate)
                {
                    var file = Path.Combine(Paths.Logs, "revit-" + DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                    File.AppendAllText(file, DateTime.Now.ToString("HH:mm:ss") + " " + level + " " + message + Environment.NewLine);
                }
            }
            catch
            {
                // logging must never break Revit
            }
        }
    }
}
