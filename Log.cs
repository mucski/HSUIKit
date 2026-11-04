using System;
using System.IO;

namespace HSUIKit
{
    // Writes to the shared log file Plugins/Logs/HSPlugins.debug.log, and only when
    // Plugins/Logs/enabled.txt exists. Create that file to turn logging on.
    internal static class Log
    {
        private const string PluginName = "HSUIKit";
        private const string LogDir = "Plugins/Logs";
        private const string LogPath = LogDir + "/HSPlugins.debug.log";
        private const string EnabledMarker = LogDir + "/enabled.txt";

        public static void ClearOnStart()
        {
            // No-op: the log file is shared across every plugin now, so no single plugin's
            // startup should truncate what other plugins (or earlier sessions) already wrote.
        }

        public static void Write(string message)
        {
            try
            {
                if (!File.Exists(EnabledMarker)) return;
                Directory.CreateDirectory(LogDir);
                File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss.fff") + "  [" + PluginName + "]  " + message + Environment.NewLine);
            }
            catch { }
        }
    }
}
