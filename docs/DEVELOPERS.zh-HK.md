# 開發指南

[English](DEVELOPERS.md) · [建置](BUILD.md) · [測試矩陣](TEST-MATRIX.md)

NinjaScript Editor 使用單一 [C# 原始檔](../src/AddOns/KINFXTradeCopier.cs)。請維持 C# 7.3、.NET Framework 4.8 及純程式碼 WPF，相依平台的類別須放在純邏輯區域以外。

## 程式邊界

- 純邏輯區域包含口數計算、風控、XML、偏好設定、日誌遮蔽及自動產生的語言表。編輯 [strings.json](../i18n/strings.json) 後執行 `python -B scripts/gen_lang.py`。保留所有格式參數，繁體中文使用書面語。
- 第二階段凍結純邏輯結束標記至 AccountRow 之前的引擎區域。正規化 SHA-256 為 `5355fcebfc877703da8cb4f08ae533b07a47513cdf7df4dc4cafb12331902030`。重新產生語言表後須再次核對。
- AccountRow 將回報轉為畫面屬性。DashboardView 使用 SessionSnapshot 顯示狀態，監察與設定各自篩選。ControlFactory 配合 CopierTheme 建立深色控制項，對話方塊各自保留草稿。
- KINFXTradeCopierTab 負責儲存及存取帳戶。開始前須成功提交設定，並在發出平倉請求前固定模式及範圍。引擎會再次核對證據。
- SettingsStore v3 分開儲存跟單設定、風控及觀察狀態。BulkEdit.Patch 只套用指定欄位，切勿跨帳戶覆寫完整記錄。重新載入不會啟動跟單。
- NotifyPrefs 可讀取舊版的分鐘設定，新版以秒儲存。提示音及電郵均可選用。記錄錯誤時應避免披露私人資料，匯出時先篩選再遮蔽。

## 執行測試

測試檔內每個無參數的 static void 方法均視為獨立案例。輔助方法須有參數或回傳值。測試程式會核對案例清單、來源雜湊及逾時狀態。純邏輯及模擬引擎每個案例各用一個程序。WPF 使用專案內建的 STA 主程式及合成資料。

修改原始碼或測試後執行 `python -B scripts/progress.py`，檢查差異，再依照[建置指南](BUILD.md)執行驗證。平台測試結果須獨立記錄，保留歷史證據原檔。
