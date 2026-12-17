[English](README.md) | **中文**

# Remote Control — 簡易遠端桌面

類似 AnyDesk 的輕量遠端桌面，只有兩支小程式，**不用安裝任何執行環境**（使用 Windows 內建的 .NET Framework 4.8），原始碼用 Windows 內建的 `csc.exe` 就能編譯。

| 程式 | 放在哪台 | 作用 |
|---|---|---|
| `RCHost.exe` | **被控端** | 背景執行、沒有視窗（右下角有圖示）。閒置時只開著監聽埠，約 1–2 MB 記憶體、0% CPU；有人連上才開始截圖 |
| `RCClient.exe` | **控制端** | 需要時才打開，輸入 IP + 密碼就連線 |
| 網頁版 | iPad / 手機 | 不用裝 App，用 Safari 打開被控端的網址即可（需 Tailscale） |

主要功能：DXGI 顯示卡擷取畫面、加密連線、兩台電腦互相複製貼上文字、檔案傳輸、遠端聲音（聽得到被控端播放的聲音）、遠端麥克風、隱私模式（被控端黑屏）、斷線後黑屏待命、網路慢時自動降解析度、喚醒時用相機連拍、挑正臉照片傳 Telegram 通知、**連 Linux（SSH，類似 MobaXterm：左邊檔案欄、右邊終端機）**、中文 / English 介面切換。

> 系統需求：Windows 10 / 11（.NET Framework 4.8，Windows 10 1903 以後內建）。隱私模式需要 Windows 10 2004 以上。

## 需要準備的東西

| 項目 | 用途 | 必要嗎 | 下載 / 安裝 |
|---|---|---|---|
| **Remote Control 程式** | 被控端 + 控制端 | 必要 | [到最新版 Release 下載 `RemoteControl-Setup.exe`](https://github.com/PW-Chiu/remote-control/releases/latest) |
| .NET Framework 4.8 | 執行環境 | Windows 10 1903 以後已內建，舊系統才需要 | [微軟官方下載](https://dotnet.microsoft.com/download/dotnet-framework/net48) |
| **Tailscale**（Windows） | 不用設定路由器就能從外面連回被控端 | 強烈建議（兩台電腦都裝） | [Tailscale 下載頁](https://tailscale.com/download/windows) |
| **Tailscale**（iPad / iPhone） | iPad 網頁版連線 | 用 iPad 控制時必要 | [App Store](https://apps.apple.com/app/tailscale/id1470499037) |
| Tailscale（Android / Mac） | 其他裝置 | 選用 | [Tailscale 全平台下載](https://tailscale.com/download) |
| **Telegram** | 接收喚醒通知與相機照片 | 用喚醒通知時才需要 | [Telegram 下載](https://telegram.org/apps)、建立機器人：[@BotFather](https://t.me/BotFather) |
| **VB-Audio Virtual Cable** | 把控制端的麥克風聲音送到被控端 | 用遠端麥克風時才需要（裝在被控端） | [VB-Cable 官方網站](https://vb-audio.com/Cable/) |
| 相機（網路攝影機） | 喚醒時拍照 | 用喚醒通知拍照時才需要（被控端） | 筆電內建即可 |

### 各項設定步驟

**Tailscale**
1. 被控端、控制端（和 iPad）都安裝 Tailscale，並**登入同一個帳號**（Google / Microsoft / GitHub 帳號都可以）。
2. 在被控端的 Tailscale 圖示上可以看到這台的 IP（`100.x.x.x`），控制端就用這個 IP 連線。
3. 建議在 [Tailscale 管理頁](https://login.tailscale.com/admin/machines) 對被控端選「Disable key expiry」，避免金鑰過期後斷線。
4. iPad 上的 Tailscale 是 VPN，使用前要在 App 裡打開連線（右上角開關）。

**Telegram 機器人（喚醒通知）教學**

這個功能會在被控端「斷線後黑屏待命」時，若有人碰了那台電腦的鍵盤或滑鼠，就用相機拍照傳到你的 Telegram。機器人是你自己建立、只屬於你的，免費。

*步驟 1：建立機器人（在手機或電腦的 Telegram 操作）*
1. 安裝並登入 [Telegram](https://telegram.org/apps)。
2. 點這個連結開啟 [@BotFather](https://t.me/BotFather)，或在 Telegram 搜尋 `@BotFather`。**一定要選名字旁邊有藍色勾勾的官方帳號**，搜尋結果裡有很多名字很像的假帳號（例如 `@BotFathr`），不要點。
3. 按下方「開始」（Start），然後傳送：
   ```
   /newbot
   ```
4. BotFather 會問兩個問題：
   - **機器人的顯示名稱**：隨便取，例如 `我的電腦通知`。
   - **機器人的帳號（username）**：必須是英文、數字或底線，而且**結尾一定要是 `bot`**，例如 `my_pc_alert_bot`。如果回覆說名字被用過了，就換一個再傳。
5. 成功後 BotFather 會回一段以 `Done!` 開頭的訊息，裡面有一行 `Use this token to access the HTTP API:`，下面那串像 `1234567890:AAH...` 的文字就是**機器人金鑰（token）**。長按複製起來。

> ⚠️ 金鑰等於這個機器人的密碼：**只貼到被控端的設定視窗，不要傳給任何人、不要貼到聊天或網頁上**。萬一外流，對 @BotFather 傳 `/revoke` → 選你的機器人，就會換一組新金鑰（舊的立刻失效），再到設定視窗重新貼上即可。

*步驟 2：跟自己的機器人說話*
1. 點 BotFather 訊息裡的 `t.me/你的機器人帳號` 連結（或搜尋你剛取的 username）打開你的機器人。
2. 按「開始」（Start）。**這步一定要做**，不然機器人不知道要傳訊息給誰。

*步驟 3：在被控端設定*
1. 在被控端螢幕右下角（工作列通知區域，可能要按 `^` 展開）找到 RCHost 圖示，按右鍵 →「**喚醒通知（Telegram）…**」。
2. 在「機器人金鑰」欄位貼上剛剛的金鑰（可勾「顯示」確認有沒有貼對）。
3. 確認「被喚醒時用相機拍照」有勾（不想拍照只收文字通知就取消勾選）。
4. 按「**連結機器人**」：成功時 Telegram 會收到一則「✅ Remote Control（電腦名稱）已連結」的訊息。
   - 如果顯示「找到機器人，但還沒收到你的訊息」：回到 Telegram 對你的機器人按「開始」或隨便傳一句話，再按一次「連結機器人」。
5. 按「**測試**」：相機燈會亮約 3 秒，Telegram 會收到一張測試照片。
6. 沒問題就按「**儲存**」，設定完成。

*之後怎麼運作*
- 你從控制端斷線時勾選「斷開後黑屏待命」（或用右下角圖示「立即黑屏」），被控端就進入待命；之後第一次有人碰鍵盤或滑鼠，就會**立刻開相機連拍約 3 秒**（約 0.5 秒內開始拍），類似 iPhone 的 Live Photo：從連拍中留下十幾張候選畫面，用 Windows 內建的臉部偵測找出有清楚正臉的畫面，**只傳臉最大、最清晰的那一張**到 Telegram；完全沒拍到臉時就傳最清晰的一張。人在走動時也比較能拍到清楚的正臉。
- **每次進入黑屏待命只通知一次**，下次進入黑屏待命才會再通知；你自己從遠端連回去不會通知。
- 網路暫時不通時會自動重試幾分鐘。
- 想停用：在同一個視窗按「停用通知」。

*常見問題*
- **收不到照片、只收到文字或顯示相機錯誤**：到被控端的 Windows 設定 → 隱私權（與安全性）→ 相機，開啟「允許應用程式存取相機」以及「允許桌面應用程式存取相機」。另外確認相機沒有被其他程式（視訊會議等）佔用。
- **連結失敗，訊息裡有 `(401)` 或「未經授權」**：金鑰貼錯或已經 `/revoke` 過，請重新複製完整的金鑰。
- **連結失敗：無法連線**：被控端連不到 `api.telegram.org`，檢查網路或防火牆。
- **照片太暗或逆光**：程式會自動提亮臉部，但相機最好不要正對窗戶或強光。
- 金鑰以 Windows DPAPI 加密存在 `%LOCALAPPDATA%\RemoteControl\telegram.dat`，只有那台電腦的那個使用者能解開。

**VB-Audio Virtual Cable（遠端麥克風）**
1. 在**被控端**到 [VB-Cable 官網](https://vb-audio.com/Cable/) 下載 Windows 版 zip 並解壓。
2. 對 `VBCABLE_Setup_x64.exe` 按右鍵 →「以系統管理員身分執行」→ Install Driver → 重新開機。
3. 不用手動改預設麥克風，RCClient 工具列的「隱私／聲音」選單按「麥克風：開」時會自動切換。

---

## 一、取得程式

**方法 A：一鍵安裝（推薦）**：到 [Releases](https://github.com/PW-Chiu/remote-control/releases/latest) 下載 **`RemoteControl-Setup.exe`**，雙擊執行，勾選這台電腦要當什麼：
- **控制端**：用這台電腦操作別台電腦、連 Linux。會安裝 `RCClient`，並在桌面和開始選單建立「Remote Control」捷徑。
- **被控端**：讓別台電腦 / iPad 連進這台。會要求一次系統管理員權限，然後自動完成下面「三、安裝被控端」的所有步驟（設定密碼、登入自動啟動、防火牆）。

之後下載新版的 `RemoteControl-Setup.exe` 再執行一次就是更新，會保留原本的密碼與設定。程式都裝在 `%LOCALAPPDATA%\RemoteControl`。

**自動更新（v1.5.0 起）**：裝了被控端的電腦每 6 小時看一次 GitHub 上的最新版，有新版就下載並檢查發佈者的數位簽章，簽章正確才會在沒有人連線時自動安裝（同一台的控制端也一起更新），結果記在 `host.log`。在系統匣圖示的右鍵選單可以關閉「自動更新」或「立即檢查更新」。從 v1.5.0 以前的版本要先手動安裝一次。

Release 頁面也還有 zip（`RemoteControl-*.zip`，解壓後有 `Host` 和 `Client` 兩個資料夾），想手動安裝可以用它。

> Windows 可能會因為程式沒有數位簽章而跳出「Windows 已保護您的電腦」，按「其他資訊」→「仍要執行」即可。下載的 zip 若被封鎖，可先對 zip 按右鍵 → 內容 → 勾選「解除封鎖」再解壓。

**方法 B：自己編譯**：不需要 Visual Studio。下載原始碼後在專案資料夾開 PowerShell 執行：

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

完成後會產生：
- `dist\Host\` — 被控端（`RCHost.exe`、`install-host.cmd`、`uninstall-host.cmd`）
- `dist\Client\RCClient.exe` — 控制端
- `dist\RemoteControl-Setup.exe` — 一鍵安裝程式（包含上面全部）

## 二、建議先裝 Tailscale（兩台電腦都裝）

被控端如果在路由器後面（大部分家用網路都是），最簡單的方法是兩台都裝 [Tailscale](https://tailscale.com/download)（設定步驟見上方「需要準備的東西」）並登入同一個帳號，就能用 `100.x.x.x` 的 Tailscale IP 互連，**不用設定路由器轉發**。iPad 網頁版也必須透過 Tailscale。

不用 Tailscale 的話：被控端要有固定 IP，並在路由器把 TCP 5960 轉發（Port Forwarding）到被控電腦的內網 IP。

## 三、安裝被控端

用 `RemoteControl-Setup.exe`：在被控電腦執行並勾選「**被控端**」，下面第 1、2 步就會自動完成。

或用 zip 手動安裝：
1. 把整個 `Host` 資料夾（下載版）或 `dist\Host`（自己編譯）複製到被控電腦。
2. 雙擊 `install-host.cmd`（會要求系統管理員權限）：
   - 設定連接埠（預設 5960）和連線密碼（至少 8 字元，建議 12 字元以上）
   - 自動安裝到 `%LOCALAPPDATA%\RemoteControl`
   - 設定登入 Windows 後以系統管理員權限自動啟動（遠端才能操作系統管理員視窗）
   - 新增 Windows 防火牆規則
3. 第一次安裝後建議重新開機一次（黑屏功能才能完全遮住開始選單）。
4. 被控電腦必須**開機、已登入 Windows，且不能睡眠**，請照下面「四、關閉睡眠」設定。

## 四、關閉睡眠（被控端必做）

RCHost 執行時會請 Windows 不要睡眠，但仍建議把電源設定改好。開始功能表搜尋「PowerShell」→ 右鍵 →「以系統管理員身分執行」，一行一行貼上執行：

```powershell
# 插電時永不睡眠
powercfg /change standby-timeout-ac 0
# 用電池時永不睡眠（桌機可略過）
powercfg /change standby-timeout-dc 0
# 永不休眠
powercfg /change hibernate-timeout-ac 0
powercfg /change hibernate-timeout-dc 0
```

### 新式電腦（新式待機 / Modern Standby / S0）要多做這步

先確認是不是新式待機電腦：

```powershell
powercfg /a
```

結果第一段如果有「**待命 (S0 低電源閒置)**」或「Standby (S0 Low Power Idle)」，就是新式待機。這種電腦（多數近年的筆電、部分新桌機）**螢幕一關就會進入待機，網路也跟著斷，遠端就連不上**，所以一定要把「關閉螢幕」也設成永不：

```powershell
# 插電時螢幕永不關閉
powercfg /change monitor-timeout-ac 0
# 用電池時螢幕永不關閉（筆電需要時再執行）
powercfg /change monitor-timeout-dc 0
```

### 把新式待機改成傳統待機（選用，建議）

改成傳統待機後，螢幕關掉不會再讓電腦待機斷線，黑屏待命時也能**真的關掉背光**（不會殘留一點亮光）。以**系統管理員** PowerShell 執行，然後**重新開機**：

```powershell
reg add HKLM\System\CurrentControlSet\Control\Power /v PlatformAoAcOverride /t REG_DWORD /d 0 /f
```

重新開機後再執行一次 `powercfg /a` 確認：「待命 (S0 低電源閒置)」移到「不支援」那一段就成功了。

- 有些電腦的韌體本身不支援傳統待機（S3），改完後可能變成「沒有任何睡眠模式」，只剩休眠／關機——對被控端來說不影響使用。
- 想改回新式待機（以系統管理員執行後重新開機）：

```powershell
reg delete HKLM\System\CurrentControlSet\Control\Power /v PlatformAoAcOverride /f
```

想讓螢幕看起來是關的，請用 RCHost 右下角圖示的「立即黑屏（保持可連線）」，或斷線時勾選「斷開後黑屏待命」——畫面全黑、亮度調到最低，但不會觸發待機。

檢查是否有程式阻止或要求睡眠：

```powershell
powercfg /requests
```

## 五、連線

### Windows 控制端
打開 `RCClient.exe`，輸入 `IP` 或 `IP:埠`、密碼，按連線。建議把 `RCClient.exe` 放到 `%LOCALAPPDATA%\RemoteControl` 並在桌面建立捷徑。

- 工具列：全螢幕（或 `Ctrl+Alt+F` 切換）、兩台電腦互相複製貼上（見下方）、「畫質」選單（畫質、每秒上限、高畫質、平順、顯示卡串流）、「隱私／聲音」選單（隱私模式、麥克風、遠端聲音）、「自動配合解析度」打勾
- **兩台電腦互相複製貼上文字**：
  - 「**送出文字**」：先在你這台電腦選取文字按 Ctrl+C，按這個按鈕，再到遠端畫面按 Ctrl+V 就貼上了。
  - 「**拿回文字**」：先在遠端選取文字按 Ctrl+C，按這個按鈕，再回到你這台電腦按 Ctrl+V 貼上。
  - 滑鼠移到按鈕上會顯示這段說明。要複製「檔案」請改用「檔案傳輸」。
- 視窗在前景時，所有按鍵（含 Alt+F4、方向鍵）都送到遠端

### iPad / 網頁版
- iPad 安裝 **Tailscale**（App Store）並登入同一個帳號。
- 用 Safari 打開 `http://<被控端 Tailscale IP>:5961`（連接埠 = 主連接埠 + 1），輸入密碼連線。
- **請用「分享 → 加入主畫面」**，從主畫面打開就是全螢幕，往下滑也不會退出。
- **一個圖示連多台電腦**：在登入畫面按「＋ 新增電腦」，輸入另一台的名稱和 Tailscale IP。連線中可以按 ☰ →「切換電腦」直接換一台（有記住密碼就馬上連）。
  - 提供網頁的那台是「入口電腦」；畫面是 iPad 直接連到選的那台，不會經過入口電腦。用 HTTPS 網址（見下面的麥克風設定）建立的圖示，入口電腦開著時打開過一次後，網頁就會存在 iPad 裡，之後入口電腦關著也打得開。用 `http://` 網址建立的圖示，入口電腦一定要開著。
  - 清單和記住的密碼存在那個主畫面圖示裡，跟 Safari 是分開的：請先加入主畫面，再從圖示打開新增電腦。
  - 請一直用 `http://` 的 Tailscale 位址開啟。不要用 Cloudflare Tunnel 之類的服務公開這個網頁：它會被當成本機連線，繞過「只接受 Tailscale」的限制。
- 左下角（黑邊裡）☰ 選單：觸控方式（觸控板／直接點）、畫質、隱私模式、還原縮放、斷開。
- **觸控板模式**：單指滑動移動游標、點一下左鍵、點兩下雙擊、點一下後按住拖曳；兩指點一下右鍵、兩指滑動捲動、兩指捏合縮放。
- **直接點模式**：點哪裡就點哪裡、單指拖曳、長按右鍵。
- 可接藍牙滑鼠、巧控板、實體鍵盤（⌘ 當 Ctrl 用）。
- **打字**：按左下角 ⌨ 叫出鍵盤，可直接用中文輸入法；鍵盤上方有 Esc、Tab、Ctrl、Alt、Shift、Win、方向鍵等。Ctrl/Alt/Shift/Win 按一下亮起，再按下一個鍵就是組合鍵。
- 網頁版只接受 Tailscale 與本機連線。想關閉網頁版：在 `host.ini` 加一行 `WebPort=0`。
- 網頁版聽得到被控端的聲音（選單裡的「遠端聲音」，預設開）。
- 網頁版目前不支援剪貼簿、檔案傳輸（請用 RCClient）。

### iPad 的麥克風和攝影機（在被控端開會用）
在被控端的瀏覽器加入會議（Google Meet、Teams…），但想用 iPad 的麥克風和攝影機時使用。攝影機不用另外安裝任何軟體。

**只要做一次的設定：HTTPS 網址。** 瀏覽器只在 HTTPS 網頁上才允許使用麥克風和攝影機，所以要請 Tailscale 幫網頁版加一個 HTTPS 網址：
1. 在被控端右下角的圖示按右鍵，選「**iPad 麥克風／攝影機（啟用 HTTPS 網址）…**」。
2. 如果它說還沒開啟 HTTPS 憑證：打開 [Tailscale 管理網頁的 DNS 頁](https://login.tailscale.com/admin/dns)，在「HTTPS Certificates」按「Enable HTTPS」，再回來選一次這個選單。（開啟後，電腦在 Tailscale 裡的名稱會出現在公開的憑證紀錄裡，這是 HTTPS 憑證的正常現象。）
3. 它會顯示一個像 `https://電腦名稱.你的網路名稱.ts.net/` 的網址，在 iPad 用這個網址開啟。之前把舊網址加到主畫面的話，請用新網址重新加一次。

這個 HTTPS 網址一樣只有你自己 Tailscale 網路裡的裝置開得了。要移除的話，在被控端執行 `tailscale serve reset`。

**使用方式：** 連線後打開 ☰ 選單，打開「麥克風」或「攝影機」。每次連線一開始都是關的。
- **麥克風**：被控端要裝 VB-Audio Virtual Cable，跟 RCClient 的遠端麥克風一樣（見下方）。
- **攝影機**：被控端會多一台叫「**RemoteControl Camera**」的攝影機，在會議軟體的攝影機選單選它。**第一次使用時**，被控端上早就開著的瀏覽器看不到這台新的攝影機：把那個瀏覽器整個關掉（所有視窗）再打開。之後它就會一直在清單裡。iPad 左下角會有一個自己的小畫面（左右相反，像照鏡子）。攝影機關著時，那台攝影機是黑畫面。
- 攝影機是 1280x720、每秒約 15 張。上傳速度不夠時會跳過幾張，不會越來越慢。
- 第一次打開攝影機時，被控端才會出現這台攝影機，之後會一直留在攝影機清單裡；解除安裝被控端時會一起移除。
- Safari 切到背景時，iPadOS 會停掉麥克風和攝影機。
- RCClient（Windows）可以傳麥克風，還不能傳攝影機。

## 檔案傳輸（RCClient 工具列「檔案傳輸」）
- **本機 → 遠端**：把檔案或資料夾拖到遠端畫面上，或用選單「傳送檔案／資料夾到遠端…」。存到遠端桌面的「遠端傳來的檔案」資料夾。
- **遠端 → 本機**：在遠端檔案總管選取檔案、按 **Ctrl+C**，再按「下載遠端檔案」。存到本機的「下載\RemoteControl」。
- 同名檔案會自動改名為「檔名 (2)」，不會覆蓋。
- 改遠端存放位置：在被控端 `host.ini` 加一行 `Inbox=D:\收件匣`，再從右下角圖示選「重新啟動」。

## 隱私模式與斷線黑屏（連線視窗可勾選）
- **隱私模式**：連線期間被控端螢幕蓋一層全黑畫面、游標也隱藏；控制端照樣看得到桌面。
- **斷開後黑屏待命**：斷線後被控端保持全黑、亮度調到 0；有人在那台電腦前按鍵盤或動滑鼠就自動恢復。
- **背光**：程式會自動判斷電腦類型（可用 `powercfg /a` 自己查）：
  - **傳統待機（S3）的電腦**（多數桌機）：黑屏待命時會**真的關掉螢幕背光**，完全不亮；有人碰鍵盤滑鼠就恢復。
  - **新式待機（S0）的電腦**（多數近年筆電）：只能做到「全黑 + 最低亮度」，背光會殘留一點，因為真的關掉螢幕就會待機斷線。
- 開始功能表、工作檢視等少數系統畫面可能會蓋在黑幕上面。

## 喚醒通知（Telegram + 相機拍照）
- 被控端進入黑屏待命後，如果有人在那台電腦前按鍵盤或動滑鼠，就立刻用相機連拍約 3 秒，用 Windows 內建臉部偵測挑出正臉最清楚的一張，透過 Telegram 機器人傳給你（相機會固定影格率減少動態模糊，逆光時會自動提亮人物）。
- 每進入一次黑屏待命只通知一次；你自己從遠端連回去不會通知。
- 設定方法請看上方「需要準備的東西 → Telegram 機器人（喚醒通知）教學」。

## 平順模式（看影片）
- 畫面一直在動、而且 2 秒沒動滑鼠或鍵盤時，RCClient 會先緩衝約 0.1～0.3 秒的畫面，再以平均的速度播出：換場景時不會卡一下，聲音也跟畫面對齊。一動滑鼠或鍵盤就立刻回到即時。可在工具列「畫質」選單的「平順模式：自動/關」切換（預設開）。

## 聲音和畫面的同步測試
- 「網路紀錄 → 測試聲音和畫面有沒有對上」會讓被控端閃 12 次白色方塊、同時嗶一聲。RCClient 會量每次的閃和嗶在你這台各是什麼時候播出來，顯示兩者差幾毫秒。螢幕和喇叭本身的延遲量不到：如果你看到的閃和聽到的嗶還是沒對上，用「網路紀錄 → 聲音校正」每次 20 ms 調整。

## 遠端聲音
- 被控端正在播放的聲音（影片、音樂、系統音效）會在控制端的喇叭播出。預設開啟，可在 RCClient 工具列「隱私／聲音」選單的「遠端聲音：開/關」切換。有聲音時約用 1.5 Mbps，安靜時不佔流量，不用另外安裝任何東西。

## 遠端麥克風（把控制端的聲音當成被控端的麥克風）
- 被控端先安裝免費的 [VB-Audio Virtual Cable](https://vb-audio.com/Cable/)（以系統管理員執行 `VBCABLE_Setup_x64.exe` → Install Driver → 重新開機）。
- 連線後按工具列「隱私／聲音」選單裡的「麥克風：關」切成「開」，被控端會自動把預設麥克風切到「CABLE Output」；關閉或斷線時自動切回。

## 效能
- **顯示卡串流（Windows 控制端工具列，預設開）**：被控端用顯示卡的硬體編碼器（NVIDIA NVENC、Intel Quick Sync、AMD）把畫面壓成 H.264 影片，文字更清楚、捲動更順、流量更少；控制端用 Windows 內建的解碼器解開。沒有硬體編碼器或控制端是舊版時自動改用一般方式。內顯 + 獨顯的筆電若螢幕接在內顯上，會用內顯的編碼器。
- **自動配合解析度（Windows 控制端工具列，預設開）**：被控端有剛好符合控制端畫面大小的解析度時（通常是全螢幕，例如 2560×1600 → 1920×1080），連線期間暫時換成它，文字最清楚；沒有剛好的就維持原本的解析度。斷線後自動改回。被控端接多個螢幕時不調整。
- **顯示卡顯示**：Windows 控制端用 Direct2D 由顯示卡縮放（高品質三次演算法）、顯示畫面，只上傳有變動的區域，不用 CPU 縮放；不支援時自動改回一般方式。
- **每秒上限 30 / 60 fps**（控制端工具列）：網路或電腦比較慢時選 30 比較穩定；顯示卡串流也用同樣的張數。
- `network.log` 會記下解碼、顯示所花的時間和每秒顯示次數；`host.log` 會記下用的是哪個編碼器、每秒上限。
- **高畫質模式**（控制端工具列或 iPad 選單）：顯示卡串流改成接近無損（1080p 最多約 60 Mbps；網路跟不上時被控端會自動降低位元率，避免畫面卡一下）；一般方式下不送模糊的過渡畫面、畫質至少 90、網路慢也不降解析度。
- 用 DXGI Desktop Duplication 擷取畫面，畫面沒變時幾乎不吃 CPU；不支援時自動改用 GDI。
- 大範圍變動先用較低畫質送，停下來後自動補成清晰版。
- 游標由控制端自己畫，移動不用等畫面。
- **網路慢時自動降解析度**：被控端估計網路速度，太慢時（例如 Tailscale 走中繼）自動改送長寬各一半的畫面；區網或網路變快會自動換回。
- 效能統計每 10 秒寫在被控端 `host.log`，包括等網路的比例和兩張畫面之間最久隔多久（看得出有沒有卡一下）。
- **小動畫自動降低更新次數**：超過 1 秒沒有操作、而且只有一小塊畫面在動（轉圈、計時）時，每秒最多送 5 張；一有操作或大範圍變動就恢復。想調整，在被控端 `host.ini` 加一行 `IdleFps=10`（每秒張數），`IdleFps=0` 則不限制，改完重新啟動 RCHost。
- **網路紀錄**：連線時每 10 秒把兩端的網路狀況寫進被控端的 `network.log`（右下角圖示 →「查看網路紀錄」）。控制端會 ping 路由器、`1.1.1.1` 和被控端。覺得卡的時候按工具列「網路紀錄 → 標記：現在很卡」。網頁版只有被控端那一半的紀錄。
- 檢查 Tailscale 是否直連：`tailscale ping <對方 IP>`，看到 `via DERP(...)` 就是走中繼（較慢）。
- 被控端更新後，控制端的 RCClient 也建議換成同一版。

## 安全性
- 密碼不在網路上傳送：用 PBKDF2-SHA256 推導金鑰做挑戰/回應，雙方互相驗證。
- 畫面與鍵盤資料用 AES-256 加密 + HMAC-SHA256 防篡改。
- 同一 IP 連續輸錯 5 次封鎖 10 分鐘；連線紀錄在 `%LOCALAPPDATA%\RemoteControl\host.log`。
- 連線紀錄會自動清理：超過 **5 天**的紀錄會自動刪除（開機啟動時與之後每 6 小時檢查一次）。想保留久一點，在 `host.ini` 加一行 `LogDays=10`（天數）；`LogDays=0` 則不自動刪除。
- 被控端只保存經 DPAPI 加密的金鑰，不保存明文密碼。

## 限制
- UAC 提示（「是否允許此應用程式變更您的裝置」）可以遠端看到並點選：RCHost 以系統管理員執行，會啟動一個小小的 SYSTEM 幫手（`RCHelper.exe`，已內建在 RCHost 裡，不用另外安裝）來擷取並操作 UAC 的安全桌面，提示出現時會自動切換。若要關閉，在 `host.ini` 加上 `SecureDesktop=0`。
- 仍無法操作 Windows 鎖定畫面，或還沒有人登入前的登入畫面。被控端請不要鎖定畫面。
- 不支援 Ctrl+Alt+Del。
- 畫面用 JPEG 差異傳輸，適合一般操作，不適合看影片、玩遊戲。

## 連 Linux（SSH）：檔案欄 + 終端機
可以連到任何你有 SSH 帳號的 Linux 電腦，Linux 那邊不用安裝任何東西。視窗用法類似 MobaXterm：**左邊是檔案欄、右邊是終端機**，每個連線一個分頁。

1. 在 RCClient 連線視窗最上面的滑桿，從「電腦」滑到「**Linux**」（滑回「電腦」就是遠端桌面）。
2. 輸入主機位址、埠（通常是 22）、帳號、密碼。勾「記住密碼」會用 Windows DPAPI 加密存在這台電腦（只有你的 Windows 帳號解得開）。存過的連線會出現在左邊清單。
3. 第一次連線會請你確認主機的金鑰指紋；之後若指紋改變會跳出警告（可能是主機重灌，也可能有人冒充主機）。

**終端機（右邊）**：完整的 xterm-256color 終端機，支援顏色、中文寬字元、`vim`、`htop`、`nano`、`less`，全螢幕程式也能用滑鼠。
- 用滑鼠選取文字就會自動複製；按右鍵有「複製 / 貼上 / 字放大 / 字縮小」。也可以用 Ctrl+Shift+C / Ctrl+Shift+V；Ctrl+C 會送給 Linux（中斷程式）。
- 滑鼠滾輪或 Shift+PgUp/PgDn 往回看（保留 5000 行）；Ctrl+滾輪 或 Ctrl+= / Ctrl+- 調整字型大小。
- 點進終端機時，輸入法會自動切成英文模式；要打中文按 Shift 切換。
- 連線結束後，在終端機按 Enter（或按上方「重新連線」）就會重新連線。Ctrl+Shift+T 開新分頁，Ctrl+Tab 切換分頁。

**檔案欄（左邊，SFTP）**：
- 雙擊資料夾進入；雙擊檔案會下載一份暫存並用 Windows 對應的程式開啟（只是查看，修改後要再上傳）。
- **上傳**：從檔案總管把檔案或資料夾拖進清單，或按「上傳」。**下載**：把檔案或資料夾直接拖到桌面或任何資料夾（放開滑鼠時才開始下載），或選取後按「下載」（資料夾會連同裡面的檔案一起下載）。
- 右鍵選單有：新資料夾、改名（F2）、刪除（Del，會先確認，刪除後無法復原）、複製路徑、「終端機切換到這個資料夾」。
- 「**跟隨**」（預設開啟）：你在終端機 `cd` 到哪裡，檔案欄幾乎馬上跟到哪裡（bash、zsh、tcsh/csh 都可以）。
- 「**指令速查**」（Ctrl+Shift+H）：列出常用的 Linux 快捷鍵和指令，上方可以用白話搜尋（例如「解壓縮」「看硬碟還剩多少」「強制結束程式」「vim 存檔離開」，簡體也可以）；包含 vi / vim 的移動、編輯、搜尋取代、視窗等快捷鍵；雙擊或按 Enter 會把指令貼到終端機，不會自動執行。

- 檔案欄可以用 **Ctrl + 滾輪**（或 Ctrl + = / - / 0）放大縮小，跟終端機一樣；大小會記住。

**學校 / 公司 VPN（通用，任何 VPN App 都可以）**：如果那台 Linux 只有在學校、公司或實驗室網路裡才連得到，要先連 VPN。每個地方用的 VPN 不一樣，所以可以自己選：
- 視窗最下方「**VPN ▾ → VPN 設定…**」（或連線視窗的「VPN 設定…」）選這台電腦用的 VPN App，可以設定好幾個。內建支援 **FortiClient、Cisco Secure Client / AnyConnect、GlobalProtect、OpenVPN GUI、OpenVPN Connect、WireGuard、Ivanti / Pulse Secure、Windows 內建 VPN**，其他 App 用「其他 App（自己選）」選它的程式。第一次開啟時會自動加入這台電腦已安裝的 VPN App。
- 連線設定裡的「**VPN**」選這台主機要先連哪個 VPN。連線時如果 VPN 還沒連，程式會**自動幫你連**：有連線指令就執行（例如 Windows 內建 VPN、OpenVPN GUI），否則打開 App 並自動按它的「連線」按鈕；需要輸入密碼或驗證碼時請在 App 裡完成，連上後自動繼續登入。
- 打開「**連線都結束後自動中斷 VPN**」：這台主機的分頁都關掉後約 10 秒，程式會自動中斷 VPN。**只會中斷由程式幫你連上的 VPN**，你自己先連好的不會動。
- 程式用「網卡關鍵字」判斷 VPN 是否已連線（VPN 連上時會出現的網路介面卡名稱）；已知的 App 會自動填好，其他 App 可以按「挑選…」從目前的網卡選。自動按不到按鈕的 App，可以在「連線指令 / 中斷指令」填它的命令列指令。
- VPN 密碼只存在 VPN App 裡，RCClient 不會讀取。

### iPad 也能連 Linux（網頁版）
在 iPad 網頁版登入畫面或 ☰ 選單點「**連 Linux（SSH）**」（或直接開 `http://被控端的 Tailscale IP:埠/linux`）。SSH 連線是由**被控端那台電腦**建立的，iPad 只負責顯示，所以：
- **有多台電腦時，選有裝 VPN 的那台**：在 Linux 頁的「經過」按「更換」。遠端桌面和 Linux 可以選不同的電腦，各自記住。每台電腦的 Linux 連線清單、VPN 設定是分開的。被選的電腦也要更新到這一版，上傳和文字預覽才能用。
- **VPN 只要在被控端電腦上連線**（在那台電腦的 RCClient 設定好用哪個 VPN App），iPad 不用裝 VPN。連線設定裡選了 VPN 的話，那台電腦會自動幫你連；自動連不上（例如要輸入驗證碼）時，網頁會請你切到遠端桌面完成，連上後自動繼續登入。也可以設定「連線都結束後自動中斷 VPN」。
- 左邊（直向時按「文件」打開）是檔案欄：點資料夾進入、⋯ 或長按有更多動作（打開預覽、下載到 iPad、重新命名、刪除、在終端機 cd 到這裡）；「上傳」可選 iPad 的檔案或照片上傳；「跟隨」會跟著終端機的資料夾；「圖格」用縮圖方格顯示，方便找圖片。
- **看圖片**：點圖片全螢幕檢視，雙指縮放、點兩下放大、左右滑換上一張 / 下一張、往下滑關閉；「下載」存到 iPad，長按圖片可「加入照片」。
- 終端機下方有 Esc、Tab、Ctrl、Alt、方向鍵等 iPad 鍵盤沒有的按鍵；「複製文字」可選取終端機裡的文字複製；A− / A＋ 調整字體大小。
- iPad 切到別的 App 時連線會中斷，回來會自動重連並接續原本的終端機（被控端會保留 SSH 連線 15 分鐘）。
- 連線清單和「記住的密碼」存在被控端電腦（跟那台電腦上的 RCClient 共用，密碼用 Windows DPAPI 加密）。

## 介面語言（中文 / English）
- **被控端**：右下角圖示 →「語言 / Language」→ 選「中文」或「English」，選單立即切換。
- **控制端**：連線視窗左下角按「English」或「中文」。
- **網頁版**：登入畫面下方或 ☰ 選單裡的「English / 中文」按鈕（每台 iPad 各自記住）。
- 第一次使用時會依 Windows 顯示語言自動選擇；同一台電腦的被控端與控制端共用設定（存在 `%LOCALAPPDATA%\RemoteControl\lang.txt`）。

## 改密碼與移除
- 改密碼：右下角圖示選「修改密碼」，或執行 `%LOCALAPPDATA%\RemoteControl\RCHost.exe --setup` 後重新啟動 RCHost。
- 移除：執行 `Host` 資料夾裡的 `uninstall-host.cmd`。或以系統管理員 PowerShell 手動移除：

```powershell
Get-Process RCHost -ErrorAction SilentlyContinue | Stop-Process -Force
schtasks /Delete /TN RemoteControlHost /F
netsh advfirewall firewall delete rule name="RemoteControl Host"
Remove-Item "$env:LOCALAPPDATA\RemoteControl" -Recurse -Force
```

## 授權

[MIT License](LICENSE)

連 Linux（SSH）功能使用 [SSH.NET](https://github.com/sshnet/SSH.NET) 2023.0.0（`Renci.SshNet.dll`，MIT 授權，見 Client 資料夾裡的 `SSH.NET-LICENSE.txt`）。網頁版終端機使用 [xterm.js](https://github.com/xtermjs/xterm.js) 5.5.0（MIT 授權，見 Host 資料夾裡的 `xterm.js-LICENSE.txt`）。
