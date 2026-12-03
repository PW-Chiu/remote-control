// 介面語言（中文 / English）。設定存在 %LOCALAPPDATA%\RemoteControl\lang.txt，被控端與控制端共用。
// 沒有設定時：Windows 顯示語言是中文就用中文，否則用英文。
using System;
using System.Globalization;
using System.IO;

namespace RemoteControl
{
    static class L
    {
        public static bool En;

        static L() { Load(); }

        /// <summary>依目前語言回傳中文或英文字串。</summary>
        public static string T(string zh, string en) { return En ? en : zh; }

        static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteControl", "lang.txt"); }
        }

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    string v = File.ReadAllText(FilePath).Trim().ToLowerInvariant();
                    if (v == "en") { En = true; return; }
                    if (v == "zh") { En = false; return; }
                }
            }
            catch { }
            En = !CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        public static void Set(bool en)
        {
            En = en;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, en ? "en" : "zh");
            }
            catch { }
        }
    }
}
