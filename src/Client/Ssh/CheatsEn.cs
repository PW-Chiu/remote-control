using System;
using System.Collections.Generic;

namespace RemoteControl
{
    /// <summary>速查表的英文：說明、分類、指令裡的中文佔位字（例如「檔名」→ file）。</summary>
    static class CheatsEn
    {
        static Dictionary<string, string> desc, cat;

        public static string Desc(string zh) { Init(); string v; return desc.TryGetValue(zh, out v) ? v : zh; }
        public static string Category(string zh) { Init(); string v; return cat.TryGetValue(zh, out v) ? v : zh; }

        /// <summary>指令 / 快捷鍵裡的中文換成英文。</summary>
        public static string Command(string zh)
        {
            Init();
            string v;
            if (special.TryGetValue(zh, out v)) return v;
            foreach (string[] p in Words) zh = zh.Replace(p[0], p[1]);
            return zh;
        }

        static readonly Dictionary<string, string> special = new Dictionary<string, string>
        {
            { "選取文字 / 右鍵", "Select text / right-click" },
            { "數字G（例 50G）或 :50", "NG (e.g. 50G) or :50" },
            { "數字dd（例 5dd）", "Ndd (e.g. 5dd)" },
            { "數字yy（例 3yy）", "Nyy (e.g. 3yy)" },
            { "f字元 / t字元", "f<char> / t<char>" },
            { "r字元", "r<char>" },
            { "選取後 > / <", "Select, then > / <" },
            { "選取後 d / y / c", "Select, then d / y / c" },
            { "Ctrl+V 選多行 → I → 打字 → Esc", "Ctrl+V, select lines → I → type → Esc" },
            { ":%s/舊/新/g", ":%s/old/new/g" },
            { ":%s/舊/新/gc", ":%s/old/new/gc" },
            { ":s/舊/新/g", ":s/old/new/g" },
        };

        // 長的先換（「來源資料夾」要在「資料夾」前面）
        static readonly string[][] Words = {
            new[] { "帳號@主機:路徑", "user@host:path" }, new[] { "帳號@主機", "user@host" },
            new[] { "使用者:群組", "user:group" }, new[] { "來源資料夾", "src_folder" }, new[] { "子資料夾", "subfolder" },
            new[] { "資料夾", "folder" }, new[] { "新檔名", "newfile" }, new[] { "檔名", "file" },
            new[] { "檔案1", "file1" }, new[] { "檔案2", "file2" }, new[] { "連結名", "link" },
            new[] { "來源", "src" }, new[] { "目的", "dest" }, new[] { "舊名", "old" }, new[] { "新名", "new" },
            new[] { "目標", "target" }, new[] { "+行號", "+LINE" }, new[] { "關鍵字", "keyword" },
            new[] { "環境名", "env" }, new[] { "名稱", "name" }, new[] { "指令1", "cmd1" }, new[] { "指令2", "cmd2" },
            new[] { "指令", "cmd" }, new[] { "套件", "package" }, new[] { "網址", "url" }, new[] { "說明", "message" },
            new[] { "文字", "text" }, new[] { "=值", "=value" }, new[] { " 值", " value" }, new[] { "然後", "then" },
        };

        static void Init()
        {
            if (desc != null) return;
            cat = new Dictionary<string, string>();
            string[] cats = {
                "終端機快捷鍵", "Terminal keys",
                "檔案與資料夾", "Files & folders",
                "看檔案內容", "View files",
                "vi / vim 模式與存檔", "vi / vim modes & saving",
                "vi / vim 移動", "vi / vim moving",
                "vi / vim 編輯", "vi / vim editing",
                "vi / vim 搜尋與取代", "vi / vim search & replace",
                "vi / vim 視窗與設定", "vi / vim windows & settings",
                "搜尋", "Search",
                "權限", "Permissions",
                "壓縮 / 解壓縮", "Compress / extract",
                "程式 / 行程", "Processes",
                "tmux / screen（斷線也不怕）", "tmux / screen (survive disconnects)",
                "硬碟 / 系統資訊", "Disk / system info",
                "網路 / 傳檔", "Network / transfer",
                "Git", "Git",
                "Python / 環境", "Python / environment",
                "其他", "Other",
            };
            for (int i = 0; i < cats.Length; i += 2) cat[cats[i]] = cats[i + 1];

            desc = new Dictionary<string, string>();
            string[] d = {
                // 終端機快捷鍵
                "中斷 / 停止正在執行的程式", "Interrupt / stop the running program",
                "暫停程式並丟到背景（之後用 fg 叫回來）", "Suspend the program to the background (bring it back with fg)",
                "結束輸入；在空白命令列按 = 登出", "End input; on an empty prompt = log out",
                "清除畫面", "Clear the screen",
                "搜尋以前打過的指令（再按一次找更早的）", "Search earlier commands (press again for older ones)",
                "上一個 / 下一個打過的指令", "Previous / next command in history",
                "自動補完指令或檔名（按兩下列出所有可能）", "Complete a command or file name (press twice to list all)",
                "游標移到行首", "Move the cursor to the start of the line",
                "游標移到行尾", "Move the cursor to the end of the line",
                "游標往左 / 往右跳一個字", "Jump one word left / right",
                "刪除游標前面整段", "Delete everything before the cursor",
                "刪除游標後面整段", "Delete everything after the cursor",
                "刪除游標前一個字", "Delete the word before the cursor",
                "貼上剛才用 Ctrl+U / K / W 刪掉的文字", "Paste text just deleted with Ctrl+U / K / W",
                "復原命令列上的修改", "Undo an edit on the command line",
                "暫停 / 恢復畫面輸出（畫面不動了按 Ctrl+Q）", "Pause / resume output (screen frozen? press Ctrl+Q)",
                "再執行一次上一個指令（sudo !! = 用管理員再跑一次）", "Run the last command again (sudo !! = again as admin)",
                "貼上上一個指令的最後一個參數", "Insert the last argument of the previous command",
                "（本程式）選取即複製；右鍵選單可貼上", "(This app) selecting copies; right-click menu pastes",
                "（本程式）貼上剪貼簿", "(This app) paste the clipboard",
                // 檔案與資料夾
                "列出目前資料夾所有檔案（含隱藏檔、大小、權限）", "List all files here (hidden files, sizes, permissions)",
                "依大小排序列出檔案", "List files sorted by size",
                "依修改時間排序（最新的在前）", "List files by modified time (newest first)",
                "切換到資料夾", "Go into a folder",
                "回到上一層資料夾", "Go up one folder",
                "回到家目錄", "Go to your home folder",
                "回到上一個所在的資料夾", "Go back to the previous folder",
                "顯示目前所在的資料夾路徑", "Show the current folder path",
                "建立資料夾（可一次建多層）", "Make a folder (several levels at once)",
                "建立空白檔案（或更新修改時間）", "Create an empty file (or update its time)",
                "複製檔案", "Copy a file",
                "複製整個資料夾", "Copy a whole folder",
                "移動或改名", "Move or rename",
                "刪除檔案（不會進資源回收筒！）", "Delete a file (no recycle bin!)",
                "刪除整個資料夾（無法復原，小心）", "Delete a whole folder (cannot be undone, careful)",
                "刪除空的資料夾", "Delete an empty folder",
                "建立捷徑（符號連結）", "Make a shortcut (symbolic link)",
                "用樹狀圖顯示資料夾結構", "Show the folder structure as a tree",
                "顯示檔案詳細資訊（大小、時間、權限）", "Show file details (size, times, permissions)",
                "判斷檔案是什麼類型", "Tell what type a file is",
                "顯示檔案的完整路徑", "Show a file's full path",
                // 看檔案內容
                "顯示整個檔案內容", "Print the whole file",
                "分頁看檔案（q 離開、/ 搜尋、空白鍵下一頁）", "Page through a file (q quits, / searches, space = next page)",
                "看檔案前 20 行", "Show the first 20 lines",
                "看檔案最後 20 行", "Show the last 20 lines",
                "即時追蹤檔案新增的內容（看 log）", "Follow new lines as they are added (watch a log)",
                "算檔案有幾行", "Count lines in a file",
                "比較兩個檔案的差異", "Compare two files",
                "用 nano 編輯檔案（Ctrl+O 存檔、Ctrl+X 離開）", "Edit with nano (Ctrl+O saves, Ctrl+X quits)",
                "用 vim 開啟 / 建立檔案", "Open / create a file in vim",
                "開啟檔案並跳到第幾行", "Open a file at a given line",
                "唯讀模式開啟（不會改到檔案）", "Open read-only (won't change the file)",
                "左右並排比較兩個檔案", "Compare two files side by side",
                // vim 模式與存檔
                "回到一般模式（按錯不知道在哪個模式就先按 Esc）", "Back to normal mode (lost? press Esc first)",
                "在游標前開始輸入（進入輸入模式）", "Insert before the cursor (insert mode)",
                "在游標後開始輸入", "Insert after the cursor",
                "在行首 / 行尾開始輸入", "Insert at line start / end",
                "在下面 / 上面新增一行並開始輸入", "Open a new line below / above",
                "開始選取（字元）", "Start selecting (characters)",
                "整行選取", "Select whole lines",
                "區塊（直行）選取", "Block (column) selection",
                "取代模式（直接覆寫文字）", "Replace mode (type over text)",
                "存檔", "Save",
                "存檔並離開（也可以按 ZZ）", "Save and quit (or press ZZ)",
                "離開（沒修改時）", "Quit (no changes)",
                "不存檔強制離開", "Quit without saving",
                "另存新檔", "Save as a new file",
                "忘了用 sudo 開檔時，用管理員權限存檔", "Save as admin when you forgot sudo",
                "開啟另一個檔案", "Open another file",
                "放棄修改，重新載入檔案", "Discard changes and reload",
                // vim 移動
                "左 下 上 右（方向鍵也可以）", "Left down up right (arrow keys work too)",
                "跳到下一個 / 上一個字的開頭", "Jump to the next / previous word start",
                "跳到這個字的結尾", "Jump to the end of the word",
                "跳到行首 / 第一個非空白字 / 行尾", "Line start / first non-blank / line end",
                "跳到檔案開頭 / 結尾", "Go to the top / bottom of the file",
                "跳到第幾行", "Go to line N",
                "往下 / 往上翻一頁", "Page down / up",
                "往下 / 往上翻半頁", "Half page down / up",
                "跳到對應的括號", "Jump to the matching bracket",
                "跳到畫面頂端 / 中間 / 底部", "Jump to the top / middle / bottom of the screen",
                "把目前這行捲到畫面中間", "Scroll the current line to the middle",
                "在這行往右跳到某個字元（; 跳下一個）", "Jump right to a character on this line (; = next)",
                "跳回 / 跳往之前的位置", "Jump back / forward through earlier positions",
                "設定書籤 a / 跳回書籤 a", "Set mark a / jump to mark a",
                // vim 編輯
                "刪除游標上的字元", "Delete the character under the cursor",
                "刪除（剪下）整行", "Delete (cut) the line",
                "刪除（剪下）好幾行", "Delete (cut) several lines",
                "刪除一個字 / 到行尾 / 到檔案結尾", "Delete a word / to line end / to file end",
                "刪除到行尾", "Delete to the end of the line",
                "複製整行", "Copy (yank) the line",
                "複製好幾行", "Copy several lines",
                "複製一個字 / 到行尾", "Copy a word / to line end",
                "貼上在游標後 / 前", "Paste after / before the cursor",
                "復原", "Undo",
                "重做（取消復原）", "Redo",
                "重複上一個編輯動作", "Repeat the last edit",
                "改寫一個字 / 整行 / 到行尾（刪掉並進入輸入）", "Change a word / line / to line end (delete and insert)",
                "把游標上的字元換成另一個", "Replace the character under the cursor",
                "把下一行接到這一行後面", "Join the next line onto this one",
                "整行縮排 / 取消縮排", "Indent / unindent the line",
                "選取範圍縮排 / 取消縮排", "Indent / unindent the selection",
                "整個檔案自動排版縮排", "Re-indent the whole file",
                "切換大小寫", "Toggle case",
                "刪除 / 複製 / 改寫選取的內容", "Delete / copy / change the selection",
                "在多行前面一次加上同樣的文字（例如註解 #）", "Add the same text to many lines at once (e.g. # comments)",
                "貼上前先開這個，避免貼上時縮排亂掉（:set nopaste 關掉）", "Turn on before pasting so indents don't pile up (:set nopaste to turn off)",
                // vim 搜尋與取代
                "往下搜尋", "Search forward",
                "往上搜尋", "Search backward",
                "下一個 / 上一個搜尋結果", "Next / previous match",
                "搜尋游標上的這個字（往下 / 往上）", "Search for the word under the cursor (forward / back)",
                "整個檔案的「舊」全部換成「新」", "Replace every \"old\" with \"new\" in the file",
                "全部取代，但每個都先問", "Replace all, asking each time",
                "只取代這一行", "Replace on this line only",
                "取消搜尋結果的反白", "Clear the search highlight",
                "刪除所有含有「文字」的行", "Delete every line containing \"text\"",
                // vim 視窗與設定
                "顯示行號（:set nonumber 關掉）", "Show line numbers (:set nonumber to hide)",
                "開啟語法顏色", "Turn on syntax colours",
                "搜尋不分大小寫", "Case-insensitive search",
                "Tab 改成 4 個空白", "Tab = 4 spaces",
                "上下 / 左右分割視窗開檔案", "Open a file in a horizontal / vertical split",
                "切換到另一個分割視窗", "Switch to the other split",
                "在新分頁開檔案（gt / gT 切換分頁）", "Open a file in a new tab (gt / gT switch tabs)",
                "不離開 vim，執行 shell 指令", "Run a shell command without leaving vim",
                "把另一個檔案的內容插入進來", "Insert another file's contents",
                // 搜尋
                "在目前資料夾（含子資料夾）找檔名", "Find files by name here (and in subfolders)",
                "找資料夾", "Find folders",
                "找最近一天內改過的檔案", "Find files changed in the last day",
                "找大於 100MB 的檔案", "Find files bigger than 100 MB",
                "在所有檔案內容裡找文字（顯示行號）", "Search text inside all files (with line numbers)",
                "在檔案裡找文字（不分大小寫）", "Search text in a file (ignore case)",
                "這個指令的程式放在哪裡", "Where a command's program is",
                "從打過的指令裡找", "Search your command history",
                // 權限
                "讓檔案可以執行", "Make a file executable",
                "設定權限：自己可讀寫執行，其他人可讀可執行", "Permissions: you read/write/run, others read/run",
                "只有自己能讀寫（金鑰、密碼檔）", "Only you can read/write (keys, password files)",
                "改檔案擁有者（通常要 sudo）", "Change the owner (usually needs sudo)",
                "用管理員身分執行", "Run as administrator",
                "看自己的帳號、群組", "Show your user and groups",
                "顯示目前登入的帳號", "Show the logged-in user",
                // 壓縮
                "把資料夾壓縮成 .tar.gz", "Compress a folder to .tar.gz",
                "解壓縮 .tar.gz", "Extract a .tar.gz",
                "解開 .tar", "Extract a .tar",
                "不解壓縮，只看裡面有什麼", "List what's inside without extracting",
                "壓縮成 .zip", "Compress to .zip",
                "解壓縮 .zip", "Extract a .zip",
                "壓縮 / 解壓縮單一檔案 .gz", "Compress / extract a single .gz file",
                // 程式 / 行程
                "即時看 CPU、記憶體、正在跑的程式（q 離開）", "Live CPU, memory and running programs (q quits)",
                "比 top 好看的程式監控（如果有裝）", "A nicer top (if installed)",
                "找正在執行的程式和它的 PID", "Find a running program and its PID",
                "列出自己帳號在跑的程式", "List your own running programs",
                "結束程式", "End a program",
                "強制結束程式（關不掉時用）", "Force-kill a program (when it won't close)",
                "用名稱結束程式", "Kill programs by name",
                "在背景執行", "Run in the background",
                "登出後程式繼續跑，輸出寫到 log.txt", "Keep running after logout, output to log.txt",
                "列出背景中的工作", "List background jobs",
                "把背景 / 暫停的工作叫回前景", "Bring a background / suspended job to the front",
                "讓暫停的工作在背景繼續跑", "Resume a suspended job in the background",
                "量指令執行多久", "Time how long a command takes",
                "每 2 秒重新執行一次指令並顯示結果", "Re-run a command every 2 seconds",
                // tmux / screen
                "開一個 tmux 工作階段（斷線後程式繼續跑）", "Start a tmux session (programs keep running if you disconnect)",
                "回到 tmux 工作階段", "Reattach to a tmux session",
                "列出 tmux 工作階段", "List tmux sessions",
                "離開 tmux（裡面的程式繼續跑）", "Detach from tmux (programs keep running)",
                "tmux 左右 / 上下分割視窗", "tmux split left/right / top/bottom",
                "開一個 screen 工作階段", "Start a screen session",
                "回到 screen 工作階段", "Reattach to a screen session",
                "離開 screen（程式繼續跑）", "Detach from screen (programs keep running)",
                // 硬碟 / 系統
                "看硬碟還剩多少空間", "Free disk space",
                "看目前資料夾裡每個項目佔多少空間", "Size of each item in this folder",
                "看家目錄總共用了多少空間", "Total size of your home folder",
                "看自己帳號的硬碟配額", "Your disk quota",
                "看記憶體用量", "Memory usage",
                "看顯示卡（GPU）使用狀況", "GPU usage",
                "每秒更新顯示卡使用狀況", "GPU usage, refreshed every second",
                "CPU 有幾核", "Number of CPU cores",
                "CPU 詳細資訊", "CPU details",
                "系統核心版本", "Kernel version",
                "Linux 發行版本（Ubuntu 幾版等）", "Linux distribution and version",
                "開機多久、系統負載", "Uptime and load",
                "看有誰登入這台電腦", "Who is logged in",
                "這台電腦的名稱", "This computer's name",
                "顯示現在時間", "Current date and time",
                // 網路
                "看這台電腦的 IP", "This computer's IP addresses",
                "測試網路連不連得到", "Test whether a host is reachable",
                "下載網路上的檔案", "Download a file",
                "複製檔案到別台電腦", "Copy a file to another computer",
                "同步 / 傳大量檔案（可續傳）", "Sync / copy many files (resumable)",
                "連到另一台電腦", "Connect to another computer",
                // Git
                "看哪些檔案改過", "Which files changed",
                "拉下最新版本", "Pull the latest changes",
                "提交目前的修改", "Commit the current changes",
                "推送到遠端", "Push to the remote",
                "看最近 10 筆提交紀錄", "Last 10 commits",
                "下載整個專案", "Download a whole repository",
                "看改了什麼", "Show what changed",
                // Python
                "執行 Python 程式", "Run a Python script",
                "安裝 Python 套件", "Install a Python package",
                "列出已安裝的 Python 套件", "List installed Python packages",
                "建立並啟用虛擬環境", "Create and activate a virtual env",
                "切換 conda 環境", "Switch conda environment",
                "列出 conda 環境", "List conda environments",
                "指定用第 0 張顯示卡跑", "Run on GPU 0 only",
                "看 PATH 環境變數", "Show the PATH variable",
                "設定環境變數（bash）", "Set an environment variable (bash)",
                "設定環境變數（tcsh / csh）", "Set an environment variable (tcsh / csh)",
                "看自己用的 shell（bash / tcsh…）", "Which shell you use (bash / tcsh…)",
                // 其他
                "看指令的說明書（q 離開）", "A command's manual (q quits)",
                "看指令的簡短用法", "A command's short usage",
                "列出打過的指令", "List your command history",
                "幫指令取短名稱（bash）", "Give a command a short name (bash)",
                "登出 / 離開", "Log out / exit",
                "把輸出存成檔案（覆蓋）", "Save output to a file (overwrite)",
                "把輸出接在檔案後面", "Append output to a file",
                "把前一個指令的輸出交給下一個（管線）", "Feed one command's output to the next (pipe)",
                "排序並統計重複行", "Sort and count repeated lines",
                "印出文字", "Print text",
            };
            for (int i = 0; i < d.Length; i += 2) desc[d[i]] = d[i + 1];
        }
    }
}
