using System.Collections.Generic;
using Microsoft.Win32;

namespace GisAgent.ArcMap
{
    /// <summary>
    /// ArcGIS Desktop 版本探测。只读取本机实际安装的版本，避免把 10.8 的路径套用到其他版本。
    /// </summary>
    internal static class ArcMapVersions
    {
        /// <summary>支持范围，顺序即自动选择优先级（从新到旧）。</summary>
        internal static readonly string[] Supported = { "10.8", "10.7", "10.6", "10.5", "10.4", "10.3" };

        /// <summary>按从新到旧返回本机已安装的 Desktop 版本。</summary>
        internal static IEnumerable<string> InstalledDesktop()
        {
            foreach (var version in Supported)
            {
                if (InstallDirectory(version) != null) yield return version;
            }
        }

        /// <summary>返回指定版本的安装目录；未安装时返回 null。</summary>
        internal static string InstallDirectory(string version)
        {
            // WOW6432Node 是 ArcMap 32 位安装的常规位置；两种视图都查，兼容 64 位注册表重定向环境。
            return Read(@"SOFTWARE\WOW6432Node\ESRI\Desktop" + version) ??
                   Read(@"SOFTWARE\ESRI\Desktop" + version);
        }

        private static string Read(string path)
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var key = machine.OpenSubKey(path))
                {
                    var directory = key?.GetValue("InstallDir") as string;
                    if (!string.IsNullOrWhiteSpace(directory)) return directory.TrimEnd('\\');
                }
            }
            return null;
        }
    }
}
