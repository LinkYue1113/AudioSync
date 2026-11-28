// 极简键值配置（不依赖任何序列化库）。
// 优先存在程序自己所在的目录（绿色版，拷走即带走配置）；那里不可写（比如装在
// Program Files）时退回 %APPDATA%\AudioSync。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AudioSync.Core
{
    internal static class Settings
    {
        private static string _dir;

        public static string Directory
        {
            get
            {
                if (_dir != null) return _dir;

                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                if (CanWrite(exeDir))
                {
                    _dir = exeDir;
                    return _dir;
                }

                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                _dir = Path.Combine(appData, "AudioSync");
                return _dir;
            }
        }

        public static string FilePath
        {
            get { return Path.Combine(Directory, "settings.ini"); }
        }

        /// <summary>真正往这个目录写一个临时文件，判断是否可写（只做一次）。</summary>
        private static bool CanWrite(string dir)
        {
            string probe = null;
            try
            {
                if (string.IsNullOrEmpty(dir)) return false;
                probe = Path.Combine(dir, ".audiosync-write-test");
                File.WriteAllText(probe, "ok");
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (probe != null)
                {
                    try { if (File.Exists(probe)) File.Delete(probe); }
                    catch (Exception) { }
                }
            }
        }

        public static Dictionary<string, string> Load()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(FilePath)) return map;
                foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    map[key] = val;
                }
            }
            catch (Exception)
            {
            }
            return map;
        }

        public static void Save(Dictionary<string, string> map)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);

                // 先写临时文件再替换，避免断电/崩溃把配置写成半截
                string tmp = FilePath + ".tmp";
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                sb.AppendLine("# AudioSync 配置（删掉本文件即恢复默认）");
                List<string> keys = new List<string>(map.Keys);
                keys.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string k in keys)
                {
                    sb.Append(k).Append('=').Append(map[k]).AppendLine();
                }
                File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
            }
            catch (Exception)
            {
            }
        }
    }
}
