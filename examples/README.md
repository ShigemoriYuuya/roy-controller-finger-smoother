# Examples

## `ultra_smooth_preset.json`

The author's own tuning, used daily on Steam Frame controllers. The index and middle fingers are
smoothed much more strongly than the built-in *Strong* preset (`minCutoff 0.3 / beta 0.2 /
dCutoff 0.7`), which removes almost all trigger/bumper boundary jitter at the cost of a little lag.

How to use it:

- **Easiest:** enter the values in the app (open *Advanced parameters* on each finger card), then
  click **Save as new...**.
- **Or** add the object to the `"presets"` array of `%APPDATA%\RoyFingerSmoother\config.json`.
  Quit the app first (tray icon → Exit), keep the file valid JSON, and use a name that does not
  start with `[Built-in]` or `[標準]`. The app validates the file on the next start; if it cannot
  read it, it keeps a backup named `config.corrupt_*.json` and starts with defaults.

---

## `ultra_smooth_preset.json`（日本語）

作者が Steam Frame コントローラーで普段使っている調整値です。人差し指と中指を、組み込みの「強め」よりかなり強く補正します（`minCutoff 0.3 / beta 0.2 / dCutoff 0.7`）。少し遅れが出る代わりに、トリガーとバンパーの境界での震えがほぼなくなります。

使い方:

- **簡単な方法:** アプリで各指のカードの「詳細パラメーター」を開いて値を入力し、**新規保存...** を押します。
- **または:** `%APPDATA%\RoyFingerSmoother\config.json` の `"presets"` 配列に、このオブジェクトを追加します。先にアプリを終了してください（トレイアイコン → 終了）。JSON の形式を崩さないこと、名前を `[Built-in]` や `[標準]` で始めないことに注意してください。アプリは次の起動時にファイルを検査し、読めなかった場合は `config.corrupt_*.json` という名前でバックアップを残して、初期値で起動します。
