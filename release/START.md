# Roy Assist 1.1.0-preview.1 | Windows x64

[English below](#english) · [感想・不具合 / Feedback](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/issues/new?title=%5BRoy%20Assist%20preview%5D%20) · [研究 / Research](https://github.com/ShigemoriYuuya/roy-finger-tracking-research)

## 初めに

Steam Frame コントローラーで小指や薬指が曲がりにくい方のための、未署名の実験版です。実際に SteamVR がアプリへ渡す指の姿勢を変更します。困っていない方は [通常版 1.0.3](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/releases/tag/v1.0.3) のままで大丈夫です。補正効果には個人差があります。

- 対象は通常版 1.0.3 が動作する Windows x64。通常版の外部ドライバー登録が最後の1件であることが必要です。初めての方は先に通常版で動作を確認してください。外部ドライバーを並べ替えたり削除したりして条件に合わせないでください。
- 公開ページの SHA-256 と ZIP のハッシュを Get-FileHash で照合してください。全ファイルを新規のローカル固定ドライブ上のフォルダーに展開します。上書き・同期フォルダー・リンクは避けてください。**復旧完了まで移動・削除禁止**。通常版の更新や他のドライバーの追加も復旧後に行います。
- 通常版の SteamVR 自動起動状態をメモし、ON なら通常版の画面から一時的に OFF にしてください。アドオンの無効化とは異なります。VRChat、SteamVR、両方の GUI（トレイ含む）を終了し、通常版の %APPDATA%\RoyFingerSmoother を別の場所にバックアップしてください。
- 管理者権限は不要です。展開先で PowerShell を開き、下記を1行ずつ実行します。実行ポリシーで拒否された場合は設定を緩めず中止してください。実行前にスクリプトの内容を確認してください。Check は登録を変更せず復旧用の local-recovery を作成します。Enable は SteamVR 付属の vrpathreg で通常版を外し試験版を登録します。

~~~powershell
.\Switch.ps1 Check
.\Switch.ps1 Enable
.\Start-Preview.cmd
~~~

エラーが出たら次の行に進まないでください。Check で停止した場合は登録変更なし。Enable で停止した場合は下記の Restore を実行します。

## 試す順番

1. 初回の「はい」で通常版の平滑化設定・プリセットを独立コピーします。「いいえ」は初期値。既存の試験版設定がある場合はそのまま使います。保存先は %LOCALAPPDATA%\RoyFingerSmootherPublicPreview。試験中は両版の自動起動を OFF のままにしてください。
2. SteamVR を起動します。初回は VRChat を起動せず、アドオンと接続状態を確認します。内部名 Owner3 と 1.0.3-owner.3 は実機検証したバイナリの識別子です。起動は Start-Preview.cmd から行います。
3. 同じ握り方・同じ平滑化設定で追加補正 OFF → 困る指だけ ON → OFF を比較します。小指の初期上限は関節ごとに 10°、感度は 100%。少しずつ上げてください。上限は 0～45°、感度は 100～300%、強さは 0～300%。薬指は従来の範囲です。入力がゼロのときに握りを推測する機能はありません。
4. 曲がりすぎや戻りにくさがあれば Roy Assist の全解除、またはウィンドウにフォーカスして Esc。平滑化も止める場合は平滑化マスターを OFF にします。異常が続く場合は SteamVR を終了して復旧します。
5. 研究記録は毎回 OFF で始まり、任意で有効にした場合だけローカルに記録します。自動校正や自動送信はしません。報告は文章だけで十分です。生ログや設定、復旧ファイルは公開しないでください。

## 通常版に戻す

試験版の自動起動を有効にした場合は先に解除します。記録を停止し、全解除後「アプリを終了」を選び、VRChat と SteamVR を終了します。同じフォルダーで次を実行してください。

~~~powershell
.\Switch.ps1 Restore
~~~

Stable registration verified と表示されたら元の GUI 自動起動設定を戻し、SteamVR と通常版の動作を確認します。復旧時に試験版の設定は書き戻しません。途中で停止したらフォルダーを維持し、SteamVR を起動せず、競合アプリの終了後に Restore を再実行してください。失敗が続く場合は登録ファイルを直接編集せず、個人パスを伏せて停止箇所とエラーをお知らせください。

## English

Experimental, unsigned Windows x64 build for Steam Frame controllers. It changes finger poses delivered to applications. Use stable 1.0.3 first. Its external driver must be last. Do not reorder other drivers. Verify the ZIP against the published SHA-256 and extract into a new local folder without links. Keep the folder and local-recovery intact until restored. Avoid driver changes and updates during the trial.

1. Note and disable stable GUI auto-start, not the SteamVR add-on. Exit VRChat, SteamVR and all Roy apps including tray icons. Back up %APPDATA%\RoyFingerSmoother. Use a normal PowerShell window in the extracted folder. Review the scripts. If blocked by policy, stop. Run each line separately and stop on any error.
2. Run .\Switch.ps1 Check to record the baseline without changing registration. Run .\Switch.ps1 Enable to swap registrations using SteamVR's vrpathreg. Run .\Start-Preview.cmd. Owner3 and 1.0.3-owner.3 identify the tested binaries. Keep both GUI auto-start settings off.
3. Choose Yes to copy stable smoothing settings and presets once into %LOCALAPPDATA%\RoyFingerSmootherPublicPreview. No starts fresh. Existing preview settings are kept. Start SteamVR without VRChat first. Check the connection before testing in-game.
4. Compare assist OFF, one finger ON, then OFF with the same grip and smoothing. Pinky defaults are 10° per joint and 100% sensitivity. Increase gradually within 0–45°, 100–300% sensitivity and 0–300% strength. Zero input cannot reveal a grip. For excessive curling use All OFF or Esc with the app focused. Master OFF also disables smoothing. Research recording is optional, local and initially off. No automatic calibration or upload.
5. To restore, turn off preview auto-start, stop recording and assist, quit the app, VRChat and SteamVR. Run .\Switch.ps1 Restore in the original folder. After “Stable registration verified”, restore the original GUI startup preference and check stable operation. Preview changes are not written back. Check failure leaves registration unchanged. If Enable fails, run Restore before starting SteamVR. If recovery fails, keep the folder, close conflicting programs and retry Restore. Report the failed step without paths, logs or private files. Never overwrite OpenVR registration manually.
