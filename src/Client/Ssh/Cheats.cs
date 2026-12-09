using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace RemoteControl
{
    /// <summary>一筆速查資料：快捷鍵或指令。</summary>
    class Cheat
    {
        public string Category, Command, Desc, Keywords;
        public bool IsKey;  // 快捷鍵（按的），不是打的指令
        public string Show { get { return L.En ? CheatsEn.Command(Command) : Command; } }   // 依語言顯示 / 貼上的指令
        internal string NCmd, NText, NCat; // 搜尋用（轉繁體、小寫）
    }

    /// <summary>Linux 快捷鍵 / 常用指令速查，上方可用白話搜尋（例如「解壓縮」「看硬碟還剩多少」「找檔案」）。</summary>
    class CheatForm : Form
    {
        static List<Cheat> all;
        readonly TextBox search = new TextBox();
        readonly ListView view = new ListView();
        readonly Label hint = new Label();
        readonly Action<string> insert;

        public CheatForm(Action<string> insertToTerminal)
        {
            insert = insertToTerminal;
            Text = L.T("Linux 快捷鍵與指令速查", "Linux shortcuts & commands");
            Font = new Font("Microsoft JhengHei UI", 9.5f);
            Size = new Size(900, 620);
            MinimumSize = new Size(560, 360);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            KeyPreview = true;

            Panel top = new Panel(); top.Dock = DockStyle.Top; top.Height = 64; top.Padding = new Padding(10, 10, 10, 4);
            search.Dock = DockStyle.Top; search.Font = new Font(Font.FontFamily, 12f);
            search.TextChanged += delegate { Fill(); };
            search.KeyDown += delegate (object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Down && view.Items.Count > 0) { view.Focus(); view.Items[0].Selected = true; view.Items[0].Focused = true; e.Handled = true; }
                else if (e.KeyCode == Keys.Enter && view.Items.Count > 0) { Use(view.Items[0]); e.Handled = e.SuppressKeyPress = true; }
            };
            hint.Dock = DockStyle.Bottom; hint.Height = 22; hint.ForeColor = Color.DimGray;
            hint.Text = L.T("用白話描述想做的事，例如：解壓縮、看硬碟空間、找檔案、強制結束程式、搜尋上一個指令。雙擊或 Enter 把指令貼到終端機（不會自動執行）；「:」開頭的 vim 命令要在 vim 開著時貼。",
                            "Describe what you want: extract, disk space, find file, kill process... Double-click or Enter pastes the command into the terminal (not run).");
            top.Controls.Add(hint); top.Controls.Add(search);

            view.Dock = DockStyle.Fill; view.View = View.Details; view.FullRowSelect = true; view.HideSelection = false;
            view.Columns.Add(L.T("指令 / 快捷鍵", "Command / key"), 290);
            view.Columns.Add(L.T("說明", "What it does"), 420);
            view.Columns.Add(L.T("分類", "Category"), L.En ? 190 : 120);
            view.ItemActivate += delegate { if (view.SelectedItems.Count > 0) Use(view.SelectedItems[0]); };
            view.KeyDown += delegate (object o, KeyEventArgs e)
            {
                if (e.Control && e.KeyCode == Keys.C && view.SelectedItems.Count > 0) { Clipboard.SetText(((Cheat)view.SelectedItems[0].Tag).Show); e.Handled = true; }
            };
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add(L.T("貼到終端機", "Paste into terminal"), null, delegate { if (view.SelectedItems.Count > 0) Use(view.SelectedItems[0]); });
            menu.Items.Add(L.T("複製", "Copy"), null, delegate { if (view.SelectedItems.Count > 0) Clipboard.SetText(((Cheat)view.SelectedItems[0].Tag).Show); });
            view.ContextMenuStrip = menu;

            Controls.Add(view); Controls.Add(top);
            KeyDown += delegate (object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { if (search.Text.Length > 0) search.Text = ""; else Hide(); e.Handled = true; }
                else if (e.Control && e.KeyCode == Keys.F) { search.Focus(); search.SelectAll(); e.Handled = true; }
            };
            FormClosing += delegate (object o, FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
            Shown += delegate { search.Focus(); };
            Fill();
        }

        public void ShowSearch()
        {
            if (!Visible) Show(Owner);
            Activate(); search.Focus(); search.SelectAll();
        }

        void Use(ListViewItem it)
        {
            Cheat c = (Cheat)it.Tag;
            if (c.IsKey)
            {
                // 快捷鍵不能貼：提醒在終端機按
                MessageBox.Show(this, L.T("這是快捷鍵：請在終端機裡直接按 ", "This is a key shortcut: press it in the terminal: ") + c.Show, Text);
                return;
            }
            insert(c.Show);
            Hide();
        }

        void Fill()
        {
            List<Cheat> list = Search(search.Text);
            view.BeginUpdate();
            view.Items.Clear();
            foreach (Cheat c in list)
            {
                ListViewItem it = new ListViewItem(L.En ? new string[] { c.Show, CheatsEn.Desc(c.Desc), CheatsEn.Category(c.Category) } : new string[] { c.Command, c.Desc, c.Category });
                it.Tag = c;
                if (c.IsKey) it.ForeColor = Color.MediumBlue;
                view.Items.Add(it);
            }
            view.EndUpdate();
            if (view.Items.Count > 0) view.Items[0].Selected = true;
        }

        // ===== 搜尋：把簡體轉繁體、小寫，再依關鍵字 / 中文詞片段打分數 =====

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int LCMapString(int locale, uint flags, string src, int srcLen, StringBuilder dest, int destLen);

        internal static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length + 8);
            const uint LCMAP_TRADITIONAL_CHINESE = 0x04000000;
            // 給了來源長度時結果不會補結尾的 0，只取回傳的字數
            int n = LCMapString(0x0404, LCMAP_TRADITIONAL_CHINESE, s, s.Length, sb, sb.Capacity);
            if (n > 0 && n <= sb.Capacity) s = sb.ToString().Substring(0, Math.Min(n, sb.ToString().Length));
            return s.ToLowerInvariant();
        }

        static bool IsFiller(string t)
        {
            foreach (char ch in t) if (Filler.IndexOf(ch) < 0) return false;
            return true;
        }

        static bool IsCjk(char ch) { return ch >= 0x3400 && ch <= 0x9fff; }

        // 問句裡沒意義的字，打分數時略過
        const string Filler = "我想要的了嗎呢吧啊怎麼如何怎樣一下個這那哪能可以會用把在是有請幫給到從裡中上下去來看要做該什";

        internal static List<Cheat> Search(string query)
        {
            if (all == null) all = Build();
            string q = Norm(query).Trim();
            if (q.Length == 0) return new List<Cheat>(all);
            // 大陸用語 → 台灣用語（資料是台灣用語）
            foreach (string[] p in Synonyms) if (q.Contains(p[0])) q = q.Replace(p[0], p[0] + " " + p[1] + " ");
            // 中文和英文數字黏在一起（例如「看gpu」）：拆開
            StringBuilder split = new StringBuilder();
            for (int i = 0; i < q.Length; i++)
            {
                if (i > 0 && IsCjk(q[i]) != IsCjk(q[i - 1]) && q[i] != ' ' && q[i - 1] != ' ') split.Append(' ');
                split.Append(q[i]);
            }
            q = split.ToString();

            bool viContext = false;
            {
                string[] tk = q.Split(new char[] { ' ', '	', '，', ',', '、', '?', '？' }, StringSplitOptions.RemoveEmptyEntries);
                bool hasVi = false, hasOther = false;
                foreach (string t in tk) { if (t == "vi" || t == "vim") hasVi = true; else if (!IsFiller(t)) hasOther = true; }
                viContext = hasVi && hasOther;
            }
            List<KeyValuePair<double, Cheat>> scored = new List<KeyValuePair<double, Cheat>>();
            string[] tokens = q.Split(new char[] { ' ', '\t', '，', ',', '、', '?', '？' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (Cheat c in all)
            {
                double score = 0;
                foreach (string t in tokens)
                {
                    if (IsFiller(t)) continue;
                    // 「vi / vim」加上其他詞（例如「vim 存檔」）：只當作範圍，vim 類的加分，不拿來比對指令名稱
                    if (viContext && (t == "vi" || t == "vim")) { if (c.NCat.Contains("vim")) score += 4; continue; }
                    if (c.NCmd.StartsWith(t)) score += 12;
                    else if (c.NCmd.Contains(t)) score += 8;
                    if (c.NText.Contains(t)) score += 6 + t.Length;
                    if (c.NCat.Contains(t)) score += 3;
                    // 中文：比對兩字詞片段，再比對單字（略過虛字）
                    for (int i = 0; i + 1 < t.Length; i++)
                        if (IsCjk(t[i]) && IsCjk(t[i + 1]) && c.NText.Contains(t.Substring(i, 2))) score += 2.5;
                    foreach (char ch in t)
                        if (IsCjk(ch) && Filler.IndexOf(ch) < 0 && c.NText.IndexOf(ch) >= 0) score += 0.6;
                }
                if (viContext && !c.NCat.Contains("vim")) score *= 0.4;   // 問 vim 的事：vim 以外的往後排
                if (score >= 1.5) scored.Add(new KeyValuePair<double, Cheat>(score, c));
            }
            // 分數高的在前；同分保持原本順序
            List<Cheat> result = new List<Cheat>();
            List<int> order = new List<int>();
            for (int i = 0; i < scored.Count; i++) order.Add(i);
            order.Sort(delegate (int x, int y) { int r = scored[y].Key.CompareTo(scored[x].Key); return r != 0 ? r : x.CompareTo(y); });
            // 只留和最佳結果差不多相關的（至少最高分的 35%），避免一堆只沾到一個字的結果
            double top = order.Count > 0 ? scored[order[0]].Key : 0;
            foreach (int i in order) if (scored[i].Key >= top * 0.35) result.Add(scored[i].Value);
            return result;
        }

        static readonly string[][] Synonyms = {
            new[] { "程序", "程式" }, new[] { "進程", "行程 程式" }, new[] { "文件夾", "資料夾" }, new[] { "文件", "檔案" },
            new[] { "目錄", "資料夾" }, new[] { "硬盤", "硬碟" }, new[] { "磁盤", "硬碟" }, new[] { "內存", "記憶體" },
            new[] { "屏幕", "螢幕 畫面" }, new[] { "清屏", "清除畫面" }, new[] { "默認", "預設" }, new[] { "軟件", "軟體" },
            new[] { "網絡", "網路" }, new[] { "顯卡", "顯示卡" }, new[] { "用戶", "使用者 帳號" }, new[] { "賬號", "帳號" },
            new[] { "信息", "資訊" }, new[] { "運行", "執行" }, new[] { "打開", "開啟 看" }, new[] { "關閉", "結束" },
            new[] { "查找", "搜尋 找" }, new[] { "搜索", "搜尋" }, new[] { "粘貼", "貼上" }, new[] { "拷貝", "複製" },
            new[] { "重命名", "改名" }, new[] { "後台", "背景" }, new[] { "斷開", "斷線" }, new[] { "退出", "離開 結束" },
            new[] { "上傳", "上傳 傳檔" }, new[] { "下載", "下載" }, new[] { "光標", "游標" }, new[] { "注釋", "註解" }, new[] { "復制", "複製" }, new[] { "复制", "複製" }, new[] { "最后", "最後" }, new[] { "之后", "之後" }, new[] { "前后", "前後" }, new[] { "撤銷", "復原" }, new[] { "快捷鍵", "快捷鍵" },
        };

        static List<Cheat> list;
        static void K(string cat, string key, string desc, string kw) { Add(cat, key, desc, kw, true); }
        static void C(string cat, string cmd, string desc, string kw) { Add(cat, cmd, desc, kw, false); }
        static void Add(string cat, string cmd, string desc, string kw, bool isKey)
        {
            Cheat c = new Cheat(); c.Category = cat; c.Command = cmd; c.Desc = desc; c.Keywords = kw; c.IsKey = isKey;
            c.NCmd = Norm(cmd); c.NText = Norm(desc + " " + kw + " " + CheatsEn.Desc(desc) + " " + CheatsEn.Command(cmd)); c.NCat = Norm(cat + " " + CheatsEn.Category(cat));
            list.Add(c);
        }

        static List<Cheat> Build()
        {
            list = new List<Cheat>();
            string T = "終端機快捷鍵";
            K(T, "Ctrl+C", "中斷 / 停止正在執行的程式", "停止 中止 取消 結束 卡住 跑不完 kill interrupt stop cancel");
            K(T, "Ctrl+Z", "暫停程式並丟到背景（之後用 fg 叫回來）", "暫停 背景 掛起 suspend");
            K(T, "Ctrl+D", "結束輸入；在空白命令列按 = 登出", "登出 離開 退出 結束 eof logout exit");
            K(T, "Ctrl+L", "清除畫面", "清畫面 清空 清除 螢幕 畫面 清屏 clear screen");
            K(T, "Ctrl+R", "搜尋以前打過的指令（再按一次找更早的）", "歷史 搜尋 上一個 以前 打過 指令 history reverse search");
            K(T, "↑ / ↓", "上一個 / 下一個打過的指令", "上一個 指令 歷史 history previous");
            K(T, "Tab", "自動補完指令或檔名（按兩下列出所有可能）", "補完 補齊 自動完成 檔名 complete");
            K(T, "Ctrl+A", "游標移到行首", "行首 開頭 最前面 home 游標 移動");
            K(T, "Ctrl+E", "游標移到行尾", "行尾 最後面 結尾 end 游標 移動");
            K(T, "Alt+B / Alt+F", "游標往左 / 往右跳一個字", "跳 單字 游標 移動 word");
            K(T, "Ctrl+U", "刪除游標前面整段", "刪除 清除 整行 前面 cut");
            K(T, "Ctrl+K", "刪除游標後面整段", "刪除 後面 cut");
            K(T, "Ctrl+W", "刪除游標前一個字", "刪除 單字 前一個 word");
            K(T, "Ctrl+Y", "貼上剛才用 Ctrl+U / K / W 刪掉的文字", "貼上 復原 paste yank");
            K(T, "Ctrl+_", "復原命令列上的修改", "復原 undo 還原");
            K(T, "Ctrl+S / Ctrl+Q", "暫停 / 恢復畫面輸出（畫面不動了按 Ctrl+Q）", "畫面 凍結 不動 卡住 暫停 恢復");
            K(T, "!!", "再執行一次上一個指令（sudo !! = 用管理員再跑一次）", "重複 上一個 再一次 repeat");
            K(T, "Alt+.", "貼上上一個指令的最後一個參數", "上一個 參數 最後 last argument");
            K(T, "選取文字 / 右鍵", "（本程式）選取即複製；右鍵選單可貼上", "複製 貼上 copy paste 選取");
            K(T, "Ctrl+Shift+V", "（本程式）貼上剪貼簿", "貼上 paste 剪貼簿");

            string F = "檔案與資料夾";
            C(F, "ls -la", "列出目前資料夾所有檔案（含隱藏檔、大小、權限）", "列出 檔案 清單 目錄 看 有哪些 隱藏 list");
            C(F, "ls -lhS", "依大小排序列出檔案", "排序 大小 最大 檔案 size");
            C(F, "ls -lt", "依修改時間排序（最新的在前）", "排序 時間 最新 修改 日期");
            C(F, "cd 資料夾", "切換到資料夾", "切換 進入 移動 目錄 資料夾 change directory");
            C(F, "cd ..", "回到上一層資料夾", "上一層 上層 返回 back parent");
            C(F, "cd ~", "回到家目錄", "家目錄 home 主目錄 回家");
            C(F, "cd -", "回到上一個所在的資料夾", "上一個 返回 剛才 previous");
            C(F, "pwd", "顯示目前所在的資料夾路徑", "目前 位置 路徑 在哪 現在 where path");
            C(F, "mkdir -p 資料夾/子資料夾", "建立資料夾（可一次建多層）", "建立 新增 資料夾 目錄 make directory");
            C(F, "touch 檔名", "建立空白檔案（或更新修改時間）", "建立 新增 空白 檔案 create file");
            C(F, "cp 來源 目的", "複製檔案", "複製 拷貝 copy 檔案");
            C(F, "cp -r 來源資料夾 目的", "複製整個資料夾", "複製 拷貝 資料夾 目錄 遞迴 copy folder");
            C(F, "mv 舊名 新名", "移動或改名", "移動 改名 重新命名 搬 rename move");
            C(F, "rm 檔名", "刪除檔案（不會進資源回收筒！）", "刪除 移除 刪掉 檔案 delete remove");
            C(F, "rm -r 資料夾", "刪除整個資料夾（無法復原，小心）", "刪除 移除 資料夾 目錄 整個 delete folder");
            C(F, "rmdir 資料夾", "刪除空的資料夾", "刪除 空 資料夾");
            C(F, "ln -s 目標 連結名", "建立捷徑（符號連結）", "捷徑 連結 symbolic link shortcut");
            C(F, "tree -L 2", "用樹狀圖顯示資料夾結構", "樹狀 結構 目錄 tree");
            C(F, "stat 檔名", "顯示檔案詳細資訊（大小、時間、權限）", "詳細 資訊 屬性 時間 info");
            C(F, "file 檔名", "判斷檔案是什麼類型", "類型 格式 什麼檔 type");
            C(F, "realpath 檔名", "顯示檔案的完整路徑", "完整 絕對 路徑 absolute path");

            string V = "看檔案內容";
            C(V, "cat 檔名", "顯示整個檔案內容", "顯示 內容 看 讀 印出 檔案 print read");
            C(V, "less 檔名", "分頁看檔案（q 離開、/ 搜尋、空白鍵下一頁）", "分頁 瀏覽 看 長 檔案 翻頁 page");
            C(V, "head -n 20 檔名", "看檔案前 20 行", "開頭 前面 前幾行 first lines");
            C(V, "tail -n 20 檔名", "看檔案最後 20 行", "最後 結尾 後幾行 last lines");
            C(V, "tail -f 檔名", "即時追蹤檔案新增的內容（看 log）", "即時 追蹤 log 紀錄 監看 follow 持續");
            C(V, "wc -l 檔名", "算檔案有幾行", "幾行 行數 計算 統計 count lines");
            C(V, "diff 檔案1 檔案2", "比較兩個檔案的差異", "比較 差異 不同 diff compare");
            C(V, "nano 檔名", "用 nano 編輯檔案（Ctrl+O 存檔、Ctrl+X 離開）", "編輯 修改 文字 編輯器 edit editor 簡單");

            // ===== vi / vim：大部分是在 vim 裡按的鍵（不能貼）；「:」開頭的命令可以貼進正在執行的 vim，再按 Enter =====
            string M = "vi / vim 模式與存檔";
            C(M, "vim 檔名", "用 vim 開啟 / 建立檔案", "vi vim 開啟 編輯 打開 建立 檔案 editor");
            C(M, "vim +行號 檔名", "開啟檔案並跳到第幾行", "vi vim 開啟 跳到 行號 line");
            C(M, "vim -R 檔名", "唯讀模式開啟（不會改到檔案）", "vi vim 唯讀 只看 readonly view");
            C(M, "vimdiff 檔案1 檔案2", "左右並排比較兩個檔案", "vi vim 比較 差異 diff 並排");
            K(M, "Esc", "回到一般模式（按錯不知道在哪個模式就先按 Esc）", "vi vim 一般模式 normal mode 離開 輸入 退出 模式 卡住");
            K(M, "i", "在游標前開始輸入（進入輸入模式）", "vi vim 輸入 插入 打字 insert mode 編輯 開始");
            K(M, "a", "在游標後開始輸入", "vi vim 輸入 後面 append insert");
            K(M, "I / A", "在行首 / 行尾開始輸入", "vi vim 輸入 行首 行尾 開頭 最後 insert append");
            K(M, "o / O", "在下面 / 上面新增一行並開始輸入", "vi vim 新增 一行 換行 下一行 上一行 open line");
            K(M, "v", "開始選取（字元）", "vi vim 選取 反白 visual 選擇");
            K(M, "V", "整行選取", "vi vim 選取 整行 visual line 選擇");
            K(M, "Ctrl+V", "區塊（直行）選取", "vi vim 選取 區塊 直行 欄 column block visual 多行");
            K(M, "R", "取代模式（直接覆寫文字）", "vi vim 取代 覆寫 replace mode");
            C(M, ":w", "存檔", "vi vim 存檔 儲存 保存 save write");
            C(M, ":wq", "存檔並離開（也可以按 ZZ）", "vi vim 存檔 離開 退出 關閉 save quit exit");
            C(M, ":q", "離開（沒修改時）", "vi vim 離開 退出 關閉 quit exit");
            C(M, ":q!", "不存檔強制離開", "vi vim 不存檔 強制 離開 放棄 退出 quit force discard");
            C(M, ":w 新檔名", "另存新檔", "vi vim 另存 新檔 save as");
            C(M, ":w !sudo tee %", "忘了用 sudo 開檔時，用管理員權限存檔", "vi vim sudo 管理員 權限 存檔 唯讀 readonly permission");
            C(M, ":e 檔名", "開啟另一個檔案", "vi vim 開啟 另一個 檔案 edit open");
            C(M, ":e!", "放棄修改，重新載入檔案", "vi vim 放棄 修改 重新載入 還原 reload revert");

            string Mv = "vi / vim 移動";
            K(Mv, "h j k l", "左 下 上 右（方向鍵也可以）", "vi vim 移動 游標 方向 左右 上下 move cursor");
            K(Mv, "w / b", "跳到下一個 / 上一個字的開頭", "vi vim 移動 單字 下一個字 上一個字 word");
            K(Mv, "e", "跳到這個字的結尾", "vi vim 移動 單字 結尾 end word");
            K(Mv, "0 / ^ / $", "跳到行首 / 第一個非空白字 / 行尾", "vi vim 行首 行尾 開頭 最後 移動 line start end");
            K(Mv, "gg / G", "跳到檔案開頭 / 結尾", "vi vim 開頭 結尾 第一行 最後一行 檔案 top bottom");
            K(Mv, "數字G（例 50G）或 :50", "跳到第幾行", "vi vim 跳到 行號 第幾行 goto line");
            K(Mv, "Ctrl+F / Ctrl+B", "往下 / 往上翻一頁", "vi vim 翻頁 下一頁 上一頁 page down up scroll");
            K(Mv, "Ctrl+D / Ctrl+U", "往下 / 往上翻半頁", "vi vim 翻頁 半頁 scroll half");
            K(Mv, "%", "跳到對應的括號", "vi vim 括號 對應 配對 bracket match");
            K(Mv, "H / M / L", "跳到畫面頂端 / 中間 / 底部", "vi vim 畫面 頂端 中間 底部 screen");
            K(Mv, "zz", "把目前這行捲到畫面中間", "vi vim 置中 畫面 中間 center");
            K(Mv, "f字元 / t字元", "在這行往右跳到某個字元（; 跳下一個）", "vi vim 跳到 字元 find char 行內");
            K(Mv, "Ctrl+O / Ctrl+I", "跳回 / 跳往之前的位置", "vi vim 跳回 上一個位置 返回 jump back");
            K(Mv, "ma / 'a", "設定書籤 a / 跳回書籤 a", "vi vim 書籤 標記 mark bookmark");

            string Ed = "vi / vim 編輯";
            K(Ed, "x", "刪除游標上的字元", "vi vim 刪除 字元 一個字 delete char");
            K(Ed, "dd", "刪除（剪下）整行", "vi vim 刪除 剪下 整行 一行 delete cut line");
            K(Ed, "數字dd（例 5dd）", "刪除（剪下）好幾行", "vi vim 刪除 剪下 多行 幾行 delete lines");
            K(Ed, "dw / d$ / dG", "刪除一個字 / 到行尾 / 到檔案結尾", "vi vim 刪除 單字 到行尾 到結尾 delete");
            K(Ed, "D", "刪除到行尾", "vi vim 刪除 到行尾 後面 delete end");
            K(Ed, "yy", "複製整行", "vi vim 複製 整行 一行 copy yank line");
            K(Ed, "數字yy（例 3yy）", "複製好幾行", "vi vim 複製 多行 幾行 copy yank lines");
            K(Ed, "yw / y$", "複製一個字 / 到行尾", "vi vim 複製 單字 到行尾 copy yank");
            K(Ed, "p / P", "貼上在游標後 / 前", "vi vim 貼上 paste put");
            K(Ed, "u", "復原", "vi vim 復原 還原 上一步 undo 撤銷");
            K(Ed, "Ctrl+R", "重做（取消復原）", "vi vim 重做 取消復原 redo 下一步");
            K(Ed, ".", "重複上一個編輯動作", "vi vim 重複 再一次 上一個動作 repeat");
            K(Ed, "cw / cc / C", "改寫一個字 / 整行 / 到行尾（刪掉並進入輸入）", "vi vim 改寫 修改 取代 change word line");
            K(Ed, "r字元", "把游標上的字元換成另一個", "vi vim 取代 換 字元 replace char");
            K(Ed, "J", "把下一行接到這一行後面", "vi vim 合併 接 兩行 join lines");
            K(Ed, ">> / <<", "整行縮排 / 取消縮排", "vi vim 縮排 tab indent 取消縮排 unindent");
            K(Ed, "選取後 > / <", "選取範圍縮排 / 取消縮排", "vi vim 縮排 多行 indent 選取");
            K(Ed, "gg=G", "整個檔案自動排版縮排", "vi vim 排版 自動縮排 格式化 format indent");
            K(Ed, "~", "切換大小寫", "vi vim 大小寫 大寫 小寫 case");
            K(Ed, "選取後 d / y / c", "刪除 / 複製 / 改寫選取的內容", "vi vim 選取 刪除 複製 改寫 visual");
            K(Ed, "Ctrl+V 選多行 → I → 打字 → Esc", "在多行前面一次加上同樣的文字（例如註解 #）", "vi vim 多行 註解 一次 批次 加 comment block insert");
            C(Ed, ":set paste", "貼上前先開這個，避免貼上時縮排亂掉（:set nopaste 關掉）", "vi vim 貼上 縮排 亂掉 跑掉 paste 格式");

            string Se = "vi / vim 搜尋與取代";
            K(Se, "/文字", "往下搜尋", "vi vim 搜尋 找 尋找 文字 search find");
            K(Se, "?文字", "往上搜尋", "vi vim 搜尋 往上 反向 search backward");
            K(Se, "n / N", "下一個 / 上一個搜尋結果", "vi vim 搜尋 下一個 上一個 next previous");
            K(Se, "* / #", "搜尋游標上的這個字（往下 / 往上）", "vi vim 搜尋 這個字 游標 word search");
            C(Se, ":%s/舊/新/g", "整個檔案的「舊」全部換成「新」", "vi vim 取代 替換 全部 replace substitute 換掉");
            C(Se, ":%s/舊/新/gc", "全部取代，但每個都先問", "vi vim 取代 替換 確認 逐一 replace confirm");
            C(Se, ":s/舊/新/g", "只取代這一行", "vi vim 取代 替換 這一行 replace line");
            C(Se, ":noh", "取消搜尋結果的反白", "vi vim 反白 高亮 取消 清除 highlight");
            C(Se, ":g/文字/d", "刪除所有含有「文字」的行", "vi vim 刪除 包含 符合 行 global delete");

            string Vw = "vi / vim 視窗與設定";
            C(Vw, ":set number", "顯示行號（:set nonumber 關掉）", "vi vim 行號 顯示 line number");
            C(Vw, ":syntax on", "開啟語法顏色", "vi vim 語法 顏色 上色 highlight syntax");
            C(Vw, ":set ignorecase", "搜尋不分大小寫", "vi vim 搜尋 大小寫 ignorecase");
            C(Vw, ":set tabstop=4 shiftwidth=4 expandtab", "Tab 改成 4 個空白", "vi vim tab 空白 縮排 寬度 設定");
            C(Vw, ":sp 檔名 / :vsp 檔名", "上下 / 左右分割視窗開檔案", "vi vim 分割 視窗 split 左右 上下");
            K(Vw, "Ctrl+W 然後 w", "切換到另一個分割視窗", "vi vim 切換 視窗 split window");
            C(Vw, ":tabnew 檔名", "在新分頁開檔案（gt / gT 切換分頁）", "vi vim 分頁 tab 新分頁");
            C(Vw, ":!指令", "不離開 vim，執行 shell 指令", "vi vim 執行 指令 shell 外部");
            C(Vw, ":r 檔名", "把另一個檔案的內容插入進來", "vi vim 插入 讀入 合併 檔案 read");

            string S = "搜尋";
            C(S, "find . -name \"*.txt\"", "在目前資料夾（含子資料夾）找檔名", "找 搜尋 檔案 檔名 尋找 find search 位置");
            C(S, "find . -type d -name \"名稱\"", "找資料夾", "找 搜尋 資料夾 目錄 find");
            C(S, "find . -mtime -1", "找最近一天內改過的檔案", "找 最近 修改 今天 新 recent");
            C(S, "find . -size +100M", "找大於 100MB 的檔案", "找 大檔案 佔空間 big large");
            C(S, "grep -rn \"文字\" .", "在所有檔案內容裡找文字（顯示行號）", "搜尋 內容 文字 字串 找 關鍵字 grep text 包含");
            C(S, "grep -i \"文字\" 檔名", "在檔案裡找文字（不分大小寫）", "搜尋 大小寫 內容 找 文字");
            C(S, "which 指令", "這個指令的程式放在哪裡", "在哪 位置 路徑 指令 程式 where");
            C(S, "history | grep 關鍵字", "從打過的指令裡找", "歷史 以前 打過 指令 搜尋 history");

            string P = "權限";
            C(P, "chmod +x 檔名", "讓檔案可以執行", "權限 執行 可執行 permission execute");
            C(P, "chmod 755 檔名", "設定權限：自己可讀寫執行，其他人可讀可執行", "權限 permission 755");
            C(P, "chmod 600 檔名", "只有自己能讀寫（金鑰、密碼檔）", "權限 私密 只有自己 private 600");
            C(P, "chown 使用者:群組 檔名", "改檔案擁有者（通常要 sudo）", "擁有者 owner 權限");
            C(P, "sudo 指令", "用管理員身分執行", "管理員 root 權限 superuser admin");
            C(P, "id", "看自己的帳號、群組", "帳號 群組 我是誰 user group");
            C(P, "whoami", "顯示目前登入的帳號", "帳號 我是誰 使用者 user");

            string Z = "壓縮 / 解壓縮";
            C(Z, "tar -czvf 檔名.tar.gz 資料夾", "把資料夾壓縮成 .tar.gz", "壓縮 打包 tar gz compress pack");
            C(Z, "tar -xzvf 檔名.tar.gz", "解壓縮 .tar.gz", "解壓縮 解開 tar gz extract unpack");
            C(Z, "tar -xvf 檔名.tar", "解開 .tar", "解壓縮 解開 tar extract");
            C(Z, "tar -tzvf 檔名.tar.gz", "不解壓縮，只看裡面有什麼", "查看 內容 列出 壓縮檔 list");
            C(Z, "zip -r 檔名.zip 資料夾", "壓縮成 .zip", "壓縮 打包 zip compress");
            C(Z, "unzip 檔名.zip", "解壓縮 .zip", "解壓縮 解開 zip extract");
            C(Z, "gzip 檔名 / gunzip 檔名.gz", "壓縮 / 解壓縮單一檔案 .gz", "壓縮 解壓縮 gz gzip");

            string R = "程式 / 行程";
            C(R, "top", "即時看 CPU、記憶體、正在跑的程式（q 離開）", "cpu 記憶體 效能 資源 程式 行程 監控 process 佔用");
            C(R, "htop", "比 top 好看的程式監控（如果有裝）", "cpu 記憶體 監控 程式 行程 process");
            C(R, "ps aux | grep 名稱", "找正在執行的程式和它的 PID", "程式 行程 執行中 pid 找 process 正在跑");
            C(R, "ps -u $USER", "列出自己帳號在跑的程式", "我的 程式 行程 自己 process");
            C(R, "kill PID", "結束程式", "結束 關閉 停止 砍掉 程式 kill");
            C(R, "kill -9 PID", "強制結束程式（關不掉時用）", "強制 結束 砍掉 關不掉 卡住 kill force");
            C(R, "pkill -f 名稱", "用名稱結束程式", "結束 名稱 砍掉 kill name");
            C(R, "指令 &", "在背景執行", "背景 同時 background");
            C(R, "nohup 指令 > log.txt 2>&1 &", "登出後程式繼續跑，輸出寫到 log.txt", "背景 登出 繼續 不中斷 斷線 長時間 nohup 訓練 跑很久");
            C(R, "jobs", "列出背景中的工作", "背景 工作 jobs");
            C(R, "fg", "把背景 / 暫停的工作叫回前景", "前景 叫回 恢復 foreground");
            C(R, "bg", "讓暫停的工作在背景繼續跑", "背景 繼續 background");
            C(R, "time 指令", "量指令執行多久", "時間 多久 計時 執行時間 time");
            C(R, "watch -n 2 指令", "每 2 秒重新執行一次指令並顯示結果", "重複 監看 定時 每隔 watch");

            string X = "tmux / screen（斷線也不怕）";
            C(X, "tmux new -s 名稱", "開一個 tmux 工作階段（斷線後程式繼續跑）", "斷線 不中斷 繼續 背景 tmux session 長時間 跑很久");
            C(X, "tmux attach -t 名稱", "回到 tmux 工作階段", "回到 接回 恢復 tmux attach");
            C(X, "tmux ls", "列出 tmux 工作階段", "列出 tmux list");
            K(X, "Ctrl+B 然後 D", "離開 tmux（裡面的程式繼續跑）", "離開 分離 detach tmux");
            K(X, "Ctrl+B 然後 %  /  \"", "tmux 左右 / 上下分割視窗", "分割 視窗 split tmux");
            C(X, "screen -S 名稱", "開一個 screen 工作階段", "screen 斷線 不中斷 背景");
            C(X, "screen -r 名稱", "回到 screen 工作階段", "screen 回到 接回");
            K(X, "Ctrl+A 然後 D", "離開 screen（程式繼續跑）", "screen 離開 detach");

            string D = "硬碟 / 系統資訊";
            C(D, "df -h", "看硬碟還剩多少空間", "硬碟 空間 容量 剩多少 磁碟 disk space free 滿了");
            C(D, "du -sh *", "看目前資料夾裡每個項目佔多少空間", "佔用 空間 大小 資料夾 多大 disk usage");
            C(D, "du -sh ~", "看家目錄總共用了多少空間", "家目錄 空間 用量 配額 quota");
            C(D, "quota -s", "看自己帳號的硬碟配額", "配額 空間 限制 quota");
            C(D, "free -h", "看記憶體用量", "記憶體 ram memory 用量");
            C(D, "nvidia-smi", "看顯示卡（GPU）使用狀況", "顯示卡 gpu 顯卡 cuda 使用率 記憶體 nvidia");
            C(D, "watch -n 1 nvidia-smi", "每秒更新顯示卡使用狀況", "顯示卡 gpu 即時 監控");
            C(D, "nproc", "CPU 有幾核", "cpu 核心 幾核 core");
            C(D, "lscpu", "CPU 詳細資訊", "cpu 處理器 資訊");
            C(D, "uname -a", "系統核心版本", "系統 版本 kernel linux 核心");
            C(D, "cat /etc/os-release", "Linux 發行版本（Ubuntu 幾版等）", "系統 版本 ubuntu 發行版 os");
            C(D, "uptime", "開機多久、系統負載", "開機 多久 負載 load");
            C(D, "who", "看有誰登入這台電腦", "誰 登入 使用者 線上 users");
            C(D, "hostname", "這台電腦的名稱", "電腦名稱 主機名稱 host");
            C(D, "date", "顯示現在時間", "時間 日期 現在 date");

            string N = "網路 / 傳檔";
            C(N, "ip addr", "看這台電腦的 IP", "ip 位址 網路 地址 address");
            C(N, "ping 網址", "測試網路連不連得到", "網路 連線 測試 通不通 ping");
            C(N, "wget 網址", "下載網路上的檔案", "下載 網路 檔案 download");
            C(N, "curl -O 網址", "下載網路上的檔案", "下載 網路 curl download");
            C(N, "scp 檔名 帳號@主機:路徑", "複製檔案到別台電腦", "傳檔 複製 上傳 遠端 scp copy");
            C(N, "rsync -avP 來源 帳號@主機:路徑", "同步 / 傳大量檔案（可續傳）", "同步 傳檔 續傳 備份 rsync");
            C(N, "ssh 帳號@主機", "連到另一台電腦", "連線 遠端 登入 ssh");

            string G = "Git";
            C(G, "git status", "看哪些檔案改過", "git 狀態 修改 status");
            C(G, "git pull", "拉下最新版本", "git 更新 下載 最新 pull");
            C(G, "git add . && git commit -m \"說明\"", "提交目前的修改", "git 提交 存檔 commit");
            C(G, "git push", "推送到遠端", "git 上傳 推送 push");
            C(G, "git log --oneline -10", "看最近 10 筆提交紀錄", "git 紀錄 歷史 log");
            C(G, "git clone 網址", "下載整個專案", "git 下載 專案 複製 clone");
            C(G, "git diff", "看改了什麼", "git 差異 修改 diff");

            string Y = "Python / 環境";
            C(Y, "python3 檔名.py", "執行 Python 程式", "python 執行 跑 程式 run");
            C(Y, "pip install 套件", "安裝 Python 套件", "python 安裝 套件 pip install");
            C(Y, "pip list", "列出已安裝的 Python 套件", "python 套件 列出 已安裝");
            C(Y, "python3 -m venv venv && source venv/bin/activate", "建立並啟用虛擬環境", "python 虛擬環境 venv 環境");
            C(Y, "conda activate 環境名", "切換 conda 環境", "conda 環境 切換 anaconda activate");
            C(Y, "conda env list", "列出 conda 環境", "conda 環境 列出");
            C(Y, "CUDA_VISIBLE_DEVICES=0 python3 檔名.py", "指定用第 0 張顯示卡跑", "gpu 顯示卡 指定 cuda 跑");
            C(Y, "echo $PATH", "看 PATH 環境變數", "環境變數 path 路徑");
            C(Y, "export 名稱=值", "設定環境變數（bash）", "環境變數 設定 export");
            C(Y, "setenv 名稱 值", "設定環境變數（tcsh / csh）", "環境變數 設定 tcsh csh");
            C(Y, "echo $SHELL", "看自己用的 shell（bash / tcsh…）", "shell bash tcsh 哪一種");

            string O = "其他";
            C(O, "man 指令", "看指令的說明書（q 離開）", "說明 手冊 用法 help manual 怎麼用");
            C(O, "指令 --help", "看指令的簡短用法", "說明 用法 help 參數");
            C(O, "history", "列出打過的指令", "歷史 以前 打過 紀錄 history");
            C(O, "alias ll='ls -la'", "幫指令取短名稱（bash）", "別名 縮寫 alias 捷徑");
            C(O, "clear", "清除畫面", "清畫面 清空 清除 螢幕 clear");
            C(O, "exit", "登出 / 離開", "登出 離開 結束 退出 logout exit");
            C(O, "指令 > 檔名.txt", "把輸出存成檔案（覆蓋）", "輸出 存 檔案 重新導向 寫入 redirect");
            C(O, "指令 >> 檔名.txt", "把輸出接在檔案後面", "輸出 附加 append 存 檔案");
            C(O, "指令1 | 指令2", "把前一個指令的輸出交給下一個（管線）", "管線 pipe 串接 輸出");
            C(O, "sort 檔名 | uniq -c", "排序並統計重複行", "排序 統計 重複 計數 sort uniq");
            C(O, "echo \"文字\"", "印出文字", "印出 顯示 文字 print echo");
            return list;
        }
    }
}
