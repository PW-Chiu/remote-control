// 檔案傳輸（雙向共用）。檔案切成 64 KB 加密小塊，接收端每寫入一塊回一個 Ack，
// 傳送端最多同時有 8 塊在途中，所以傳大檔時畫面與滑鼠仍然順暢。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace RemoteControl
{
    static class FileMsg
    {
        // 傳送端 -> 接收端
        public const byte Begin = 40;       // int id, string relPath, long size
        public const byte Data = 41;        // int id, bytes...
        public const byte End = 42;         // int id
        public const byte Done = 43;        // (全部送完)
        public const byte Cancel = 44;      // string reason
        // 接收端 -> 傳送端
        public const byte Ack = 45;         // int id
        public const byte Saved = 46;       // string folder
        public const byte Fail = 47;        // string reason
        // 控制端 -> 主機：要求下載主機剪貼簿裡的檔案
        public const byte DownloadRequest = 48;
        // 主機 -> 控制端：下載開始
        public const byte DownloadStart = 49; // int count, long total

        public const int ChunkSize = 64 * 1024;
        public const int Window = 8;

        public static byte[] Str(byte type, string s)
        {
            return Msg.Build(type, delegate (BinaryWriter w) { w.Write(s ?? ""); });
        }

        public static byte[] Id(byte type, int id)
        {
            byte[] m = new byte[5];
            m[0] = type;
            Buffer.BlockCopy(BitConverter.GetBytes(id), 0, m, 1, 4);
            return m;
        }

        /// <summary>把檔案/資料夾展開成 (完整路徑, 相對路徑) 清單。</summary>
        public static List<KeyValuePair<string, string>> Expand(IEnumerable<string> paths)
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            foreach (string p0 in paths)
            {
                string p = p0.TrimEnd('\\', '/');
                if (Directory.Exists(p))
                {
                    string baseName = Path.GetFileName(p);
                    if (baseName.Length == 0) baseName = "folder";
                    foreach (string f in Directory.GetFiles(p, "*", SearchOption.AllDirectories))
                        list.Add(new KeyValuePair<string, string>(f, baseName + "\\" + f.Substring(p.Length + 1)));
                }
                else if (File.Exists(p))
                    list.Add(new KeyValuePair<string, string>(p, Path.GetFileName(p)));
            }
            return list;
        }

        public static long TotalSize(List<KeyValuePair<string, string>> files)
        {
            long t = 0;
            foreach (KeyValuePair<string, string> f in files)
                try { t += new FileInfo(f.Key).Length; } catch { }
            return t;
        }

        public static void OpenFolder(string dir)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\""); } catch { }
        }
    }

    class FileSender
    {
        readonly IChannel ch;
        readonly List<KeyValuePair<string, string>> files;
        readonly SemaphoreSlim credits = new SemaphoreSlim(FileMsg.Window, FileMsg.Window);
        readonly ManualResetEvent receiverDone = new ManualResetEvent(false);
        volatile bool cancelled, remoteFailed;

        public readonly long Total;
        public long Sent;
        public volatile int FileIndex;
        public int FileCount { get { return files.Count; } }
        public volatile string Error;
        public string SavedTo;
        public Action<FileSender> Finished;

        public FileSender(IChannel ch, List<KeyValuePair<string, string>> files)
        {
            this.ch = ch;
            this.files = files;
            Total = FileMsg.TotalSize(files);
        }

        public void Start()
        {
            Thread t = new Thread(Run);
            t.IsBackground = true;
            t.Start();
        }

        void WaitCredit()
        {
            while (!credits.Wait(500))
                if (cancelled) throw new OperationCanceledException();
            if (cancelled) throw new OperationCanceledException();
        }

        void Run()
        {
            try
            {
                byte[] buf = new byte[FileMsg.ChunkSize];
                for (int i = 0; i < files.Count; i++)
                {
                    FileIndex = i + 1;
                    int id = i;
                    string rel = files[i].Value;
                    using (FileStream fs = new FileStream(files[i].Key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        long size = fs.Length;
                        WaitCredit();
                        ch.Send(Msg.Build(FileMsg.Begin, delegate (BinaryWriter w) { w.Write(id); w.Write(rel); w.Write(size); }));
                        int n;
                        while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                        {
                            WaitCredit();
                            byte[] m = new byte[5 + n];
                            m[0] = FileMsg.Data;
                            Buffer.BlockCopy(BitConverter.GetBytes(id), 0, m, 1, 4);
                            Buffer.BlockCopy(buf, 0, m, 5, n);
                            ch.Send(m);
                            Interlocked.Add(ref Sent, n);
                        }
                        ch.Send(FileMsg.Id(FileMsg.End, id));
                    }
                }
                ch.Send(new byte[] { FileMsg.Done });
                while (!receiverDone.WaitOne(500))
                    if (cancelled) throw new OperationCanceledException();
            }
            catch (Exception ex)
            {
                if (Error == null) Error = cancelled ? "已取消" : ex.Message;
                if (!remoteFailed)
                    try { ch.Send(FileMsg.Str(FileMsg.Cancel, Error)); } catch { }
            }
            Action<FileSender> f = Finished;
            if (f != null) f(this);
        }

        public void OnAck() { try { credits.Release(); } catch (SemaphoreFullException) { } }
        public void OnSaved(string folder) { SavedTo = folder; receiverDone.Set(); }
        public void OnFail(string reason) { Error = reason; remoteFailed = true; cancelled = true; }
        public void Cancel() { if (Error == null) Error = "已取消"; cancelled = true; }
    }

    class FileReceiver
    {
        readonly IChannel ch;
        public readonly string BaseDir;
        FileStream cur;
        string curPath;
        int curId = -1;
        bool failed;

        public long Total = 0;          // 下載時由 DownloadStart 告知，用來顯示進度
        public int ExpectedCount = 0;
        public long Received;
        public int Files;
        public string Error;

        public FileReceiver(IChannel ch, string baseDir)
        {
            this.ch = ch;
            BaseDir = baseDir;
        }

        /// <summary>處理一則檔案訊息。回傳 true 表示這批傳輸已結束（成功或失敗）。</summary>
        public bool Handle(byte[] m)
        {
            if (failed && m[0] != FileMsg.Done && m[0] != FileMsg.Cancel) return false;
            try
            {
                switch (m[0])
                {
                    case FileMsg.Begin:
                        {
                            BinaryReader r = Msg.Reader(m);
                            int id = r.ReadInt32();
                            string rel = r.ReadString();
                            r.ReadInt64();
                            CloseCurrent(false);
                            Directory.CreateDirectory(BaseDir);
                            curPath = Unique(Path.Combine(BaseDir, SafeRelative(rel)));
                            Directory.CreateDirectory(Path.GetDirectoryName(curPath));
                            cur = new FileStream(curPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024);
                            curId = id;
                            ch.Send(FileMsg.Id(FileMsg.Ack, id));
                            return false;
                        }
                    case FileMsg.Data:
                        {
                            int id = BitConverter.ToInt32(m, 1);
                            if (id == curId && cur != null)
                            {
                                cur.Write(m, 5, m.Length - 5);
                                Received += m.Length - 5;
                            }
                            ch.Send(FileMsg.Id(FileMsg.Ack, id));
                            return false;
                        }
                    case FileMsg.End:
                        CloseCurrent(false);
                        Files++;
                        return false;
                    case FileMsg.Done:
                        CloseCurrent(false);
                        if (!failed) ch.Send(FileMsg.Str(FileMsg.Saved, BaseDir));
                        return true;
                    case FileMsg.Cancel:
                        Error = Msg.Reader(m).ReadString();
                        CloseCurrent(true);
                        return true;
                }
            }
            catch (Exception ex)
            {
                Fail(L.T("寫入檔案失敗：", "Failed to write file: ") + ex.Message);
                return true;
            }
            return false;
        }

        /// <summary>接收端主動中止（取消、寫入失敗、斷線）。</summary>
        public void Fail(string reason)
        {
            if (failed) return;
            failed = true;
            Error = reason;
            CloseCurrent(true);
            try { ch.Send(FileMsg.Str(FileMsg.Fail, reason)); } catch { }
        }

        public void Abort()
        {
            failed = true;
            CloseCurrent(true);
        }

        void CloseCurrent(bool deletePartial)
        {
            if (cur != null)
            {
                try { cur.Dispose(); } catch { }
                cur = null;
                if (deletePartial && curPath != null) try { File.Delete(curPath); } catch { }
            }
            curPath = null;
            curId = -1;
        }

        static string SafeRelative(string rel)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            List<string> parts = new List<string>();
            foreach (string p0 in rel.Replace('/', '\\').Split('\\'))
            {
                StringBuilder sb = new StringBuilder();
                foreach (char c in p0) sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
                string p = sb.ToString().Trim().TrimEnd('.');
                if (p.Length == 0 || p == "." || p == "..") continue;
                parts.Add(p);
            }
            if (parts.Count == 0) parts.Add("file");
            return string.Join("\\", parts.ToArray());
        }

        static string Unique(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; ; i++)
            {
                string p = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(p)) return p;
            }
        }
    }
}
