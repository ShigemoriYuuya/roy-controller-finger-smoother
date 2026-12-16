# Roy Controller Finger Smoother

## Roy Assist（小指・薬指の補正）の開発を終了します

2026年12月16日

[Valve の SteamOS 0.5.12 Beta for Steam Frame 更新情報](https://store.steampowered.com/news/app/4165890/view/687524885344290655)によると、コントローラーのファームウェアで、静電容量センサーの信号を処理するフィルターが改善されました。指の可動域をより広く使えるようになり、開ききる直前や閉じきる直前で指の姿勢が止まってしまうケースが減りました。

もともと私の環境では純正のトラッキングに大きな不満はありませんでしたが、今回の更新後は、指の動きを驚くほど正確に拾ってくれると感じました。手の大きさや握り方による違いはあると思いますが、私自身は小指の追加補正を続ける必要を感じなくなりました。ここで Roy Assist の開発とテスター募集を終了します。

**今後は [Roy Controller Finger Smoother](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother) に絞り、指の細かな揺れを抑える機能や使い勝手を引き続き改善します。** 現行の安定版は [v1.0.3](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/releases/tag/v1.0.3) です。

研究や試作に関心を寄せてくださった皆さん、ありがとうございました。これまでのコードと研究記録は、今後の参考にできるよう残します。

### プレビュー版をお使いの方へ

新規導入はお勧めしません。すでに切り替えた方は、**展開先を削除する前に** [通常版に戻す手順](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/blob/preview-1.1.0-1/release/START.md#通常版に戻す) に従ってください。試験版の自動起動を解除し、Roy Assist・VRChat・SteamVR を終了して、切り替えに使った元のフォルダーで下記を実行します。

~~~powershell
.\Switch.ps1 Restore
~~~

復旧の確認後、通常版の自動起動を以前の設定に戻してください。復旧に必要な local-recovery は元の環境専用です。ZIP を再ダウンロードしても再作成されません。

---

## 以下は安定版 1.0.3 の説明です。プレビューの導入には使わないでください。

[English README](README.md)

> [!WARNING]
> **最初にお読みください。**
>
> - このプロジェクトは、すべて AI が作ったものです。私（作者）は、ソースコードを一切読んでいません。
> - ソースコードは、すべて公開します。
> - 私は責任を取ることができないので、自己責任で導入してください。
> - インストーラーはおまけです。どのような危険性があるか分からないため、ソースコードを読み、[自分でビルドする](#ソースからのビルド)ことを推奨します。
> - アップデートなどを行うつもりはありませんが、自分が愛用しているものなので、必要がある場合には更新を行います。

## 概要

SteamVR で使う **Steam Frame コントローラー**（コードネーム・通称「Roy」）向けの、非公式のコミュニティ製ツールです。
人差し指や中指のフィンガートラッキングがカクついてしまう問題を改善します。

コントローラーの指トラッキング（スケルタル入力）を補正し、静電容量センサーの境界（トリガーとバンパーの間など）で指が飛んだり、震えたり、カクッと切り替わったりするのを抑えます。速く意図的に動かしたときは、遅れずに追従します。

> **このツールでできること・できないこと**
> - **トラッキングできる範囲自体が増えるわけではありません。** 境界でカクッと飛んでしまう動きの「間」をなめらかに補間して繋ぐことで、見た目の動きを自然にするツールです。
> - **トリガーやグリップを握るときの細かい指の角度は取れません。** 現在の SteamVR 側の仕様により、トリガーやグリップ部の細かい中間入力はもともと指のポーズに反映されず、0 か 100 のような大まかな段階で切り替わります（当ツールでもその切り替わりをなめらかに見せることまでしかできません。根本的に直すには SteamVR の内部ファイルを改変する必要があるため、ここでは実装しません。詳細は [issue #3](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/issues/3) を確認してください）。

### 比較動画
- **動画1（補正なし / ありの比較）:** [X で見る](https://x.com/Shigeta_morio/status/2130337025861767654)
- **動画2（VRChat 内での実際の使用例）:** [X で見る](https://x.com/Shigeta_morio/status/2131395486850629687)

次の2つでできています。

- **SteamVR ドライバー**（`driver_roy_finger_smoother.dll`）: SteamVR の中で、手の31本のボーンを補正します。VRChat や Resonite など、どのアプリにも補正後の指が届きます。ゲームのプロセスには何も注入しません。
- **設定アプリ**（`RoyFingerSmoother.exe`）: レトロな見た目の小さな Windows アプリです。指ごとの補正の強さを調整し、プリセットを切り替え、SteamVR と一緒に自動で起動できます。変更はすぐに反映されます。

> [!IMPORTANT]
> このプロジェクトは **Valve Corporation とは関係がなく、Valve による承認やサポートも受けていません**。
> 「Steam」「SteamVR」「Steam Frame」「Valve」は Valve Corporation の商標です。
> ご利用は自己責任でお願いします。このドライバーは SteamVR の内部インターフェースを利用しているため、SteamVR の更新で仕様が変わると、更新版が出るまで補正が効かなくなる（または SteamVR がドライバーを無効にする）ことがあります。

## 主な機能

- ボーンの回転に、適応型の 1€（One Euro）フィルターをかけます。指が止まっているときは強くなめらかにし、速く動かしたときは遅れを小さくします。
- 入力側に、ゆっくり収束するバックラッシュ方式のデッドゾーンを入れています。境界での震えを消しつつ、指が伸びきらない・握りきらないといった数度のズレを残しません。
- 親指・人差し指・中指・薬指・小指（と指先の IK 用「Aux」ボーン）を別々に設定できます。左右別にも、左右共通にもできます。
- 組み込みのプリセット **強め** と **弱め** に加えて、自分のプリセットを32個まで保存できます。アプリやトレイアイコンから切り替えられます。
- 画面は英語と日本語に対応しています（再起動せずに切り替えられます）。
- SteamVR と一緒に自動で起動することもできます。

## 動作環境

- Windows 10 / 11（64ビット）。Linux ではドライバーのみ使えます（[Linux](#linuxドライバーのみ) を参照）
- Steam Frame に対応した SteamVR（ドライバーは `IVRDriverInput_003` / `_004` / `_005` をフックします）
- 設定アプリの実行には [.NET 8 デスクトップ ランタイム (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) が必要です。入っていない場合は、インストーラーが案内します。

## インストール

### インストーラー（おまけ。ソースからのビルドを推奨）

1. [Releases](../../releases) ページから `RoyFingerSmoother-Setup-vX.Y.Z-win-x64.exe` をダウンロードします。
2. **SteamVR を完全に終了します。**
3. インストーラーを実行します。管理者権限は不要です。`%LOCALAPPDATA%\Programs\RoyFingerSmoother` にインストールされ、ドライバーが SteamVR に登録されます。
4. SteamVR を起動してから、スタートメニューの **Roy Controller Finger Smoother** を開きます。

実行ファイルにはコード署名をしていないため、Windows SmartScreen の「Windows によって PC が保護されました」が表示されることがあります。その場合は **詳細情報** → **実行** を押してください。
ダウンロードしたファイルが、ここで公開しているものと同じかどうかは、同じリリースの `SHA256SUMS.txt` とハッシュ値を比べて確認できます。

```powershell
Get-FileHash .\RoyFingerSmoother-Setup-v1.0.3-win-x64.exe -Algorithm SHA256
```

アップデートするときは、SteamVR を終了してから新しいインストーラーを実行するだけです。設定とプリセットはそのまま引き継がれます。

### ポータブル版（zip）

1. `RoyFingerSmoother-Portable-vX.Y.Z-win-x64.zip` をダウンロードし、移動しない場所に展開します。
2. SteamVR を終了してから、次を実行します。
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\register_driver.ps1
   ```
3. SteamVR を起動し、`gui\RoyFingerSmoother.exe` を実行します。

削除するときは、SteamVR を終了してから `unregister_driver.ps1` を実行し、フォルダを削除します。

## 使い方

SteamVR が起動していてコントローラーの電源が入っていると、上部の状態表示が緑になり、**「SteamVR接続中・補正動作中」** と表示されます。

- **スムージング有効**: 全体のオン・オフです。
- **左右連動**: 両手に同じ設定を使います（オフのときは、編集する手を選びます）。
- **プリセット**: **[標準] 強め**、**[標準] 弱め**、自分のプリセットを切り替えます。値を変えると「＊カスタム」と表示されるので、残したいときは **上書き保存** か **新規保存...** を押します。自分のプリセットは「常駐・設定」タブで管理できます。
- 指ごとのカードには、すぐに選べる **弱 / 中 / 強** のボタンとスライダーがあります。

| パラメーター | 意味 | 目安 |
|---|---|---|
| `minCutoff`（なめらかさ） | 止まっているときのフィルターのカットオフ [Hz] | 小さいほどなめらかだが、遅れが増える |
| `beta`（速い動きへの追従） | 速く動かしたときにカットオフを上げる度合い | 大きいほど、速い動きの遅れが減る |
| `deadzoneDeg`（境界の震え抑制） | 入力のデッドゾーン [度] | 止まっているのに指が震えるときは上げる |
| `dCutoff`（速度フィルター） | 速度の推定に使うカットオフ [Hz] | 通常は 1.0 前後のままでよい |

- ウィンドウの **[X]** を押すと、通知領域（タスクトレイ）に入って動き続けます。トレイアイコンを右クリックすると、プリセットの切り替えや終了ができます。アプリを終了しても、ドライバーは最後の設定で補正を続けます。
- 「常駐・設定」タブ: 言語、自分のプリセットの管理、SteamVR と一緒に自動で起動する設定、設定フォルダを開く、初期値に戻す。

設定は `%APPDATA%\RoyFingerSmoother\config.json` に保存されます。起動するたびに、最初に保存する前のファイルを、同じフォルダの `config.bak.json` に残します。

## ドライバーが読み込まれているかの確認

`Steam\logs\vrserver.txt`（例: `C:\Program Files (x86)\Steam\logs\vrserver.txt`）を開き、次のような行があるかを確認してください。

```
roy_finger_smoother: [RoyFingerSmoother] Hooks installed (mask=0x7, updateSlots=...)
roy_finger_smoother: [RoyFingerSmoother] CreateSkeletonComponent: ... side=Left ...
```

## 困ったときは

| 症状 | 対処 |
|---|---|
| 「SteamVR未接続」のまま | SteamVR が起動しているかを確認し、`vrserver.txt`（上記）を確認してください。SteamVR の **設定 → 起動/停止 → アドオンを管理** で `roy_finger_smoother` が有効になっているかも確認してください（SteamVR はクラッシュの後にアドオンを無効にすることがあります）。 |
| 「指入力待機中」のまま | ドライバーは読み込まれていますが、まだ手のスケルトンが届いていません。コントローラーの電源を入れて、指を動かしてください。 |
| 左右が逆になる | まれに起こります（このドライバーが読み込まれる前に、別のドライバーがスケルトンを作った場合）。**左右連動** をオンにするか、SteamVR を再起動してください。 |
| 設定アプリが起動しない | .NET 8 デスクトップ ランタイム (x64) をインストールしてください。 |
| 「共有メモリにアクセスできませんでした」 | SteamVR と設定アプリを同じ権限で起動してください（両方とも通常、または両方とも管理者）。 |
| 指の動きが遅れる | **[標準] 弱め** にするか、その指の `minCutoff` / `beta` を上げてください。 |
| 止まっているのに指が震える | **[標準] 強め** にするか、`deadzoneDeg` を上げてください。 |
| 「設定ファイルを読めないため…（保護モード）」という黄色い帯が出る | ほかのソフト（ウイルス対策ソフトなど）が `config.json` を使っています。このあいだは何も保存しないので、プリセットは消えません。**設定ファイルを再読み込み** を押すか、しばらく待ってください（最小化で起動した場合は、自動で元に戻ります）。詳しくは、設定フォルダの `gui.log` を見てください。 |

**既知の制限（トリガーでの人差し指の跳び）:** 人差し指がトリガーに触れた瞬間と、トリガーを約25%引いたときに、人差し指が跳びます。これはセンサーのノイズではなく、SteamVR 自体の手のポーズ計算（`driver_vrlink`）から来ているため、このドライバーには速い意図的な動きとして届きます。人差し指の平滑化を強くすると（`minCutoff` / `beta` を下げる。たとえば [examples/ultra_smooth_preset.json](examples/ultra_smooth_preset.json)）、跳びはなめらかな動きになりますが、SteamVR が飛ばした指の位置は戻りません。根本的な修正は SteamVR 側でしかできません。分析は [issue #3](https://github.com/ShigemoriYuuya/roy-controller-finger-smoother/issues/3) を見てください。

**アンチチートについて:** このドライバーは SteamVR 自身のドライバー用プロセス（`vrserver.exe`）の中で動き、ゲームの中では動きません。変えるのは、SteamVR がアプリに渡す指のデータだけです。それでも、入力の加工を禁止しているゲームでは、そのルールに従ってください。

## アンインストール

- インストーラー版: SteamVR を終了してから、**Windows の設定 → アプリ → インストールされているアプリ → Roy Controller Finger Smoother → アンインストール** を選びます。ドライバーの登録と自動起動の設定は削除されます。設定とプリセットを削除するかは確認されます（既定は残す）。
- ポータブル版: [ポータブル版（zip）](#ポータブル版zip) を参照してください。

## ソースからのビルド

必要なもの: Visual Studio 2022（「C++ によるデスクトップ開発」。CMake を含む）、.NET 8 SDK、インストーラーを作る場合は [Inno Setup 6](https://jrsoftware.org/isinfo.php)。OpenVR のヘッダー、nlohmann/json、MinHook は、CMake の構成時に自動でダウンロードされます。

```powershell
# リリース一式のビルド: ドライバー + アプリ + ポータブル zip + インストーラー + SHA256SUMS（出力先: dist\）
powershell -ExecutionPolicy Bypass -File .\scripts\build_release.ps1

# 開発時: ドライバーをビルドし、driver\build\roy_finger_smoother を SteamVR に登録する
cmake -S driver -B driver/build -A x64
cmake --build driver/build --config Release
powershell -ExecutionPolicy Bypass -File .\scripts\register_driver.ps1   # 元に戻すときは unregister_driver.ps1
dotnet run --project gui -c Release
```

### Linux（ドライバーのみ）

> **試験的な対応です。** Linux 版は CI でビルドを確認していて、提供者から動作の報告があります。プロジェクトの作者は、Linux の PC で試していません。Windows の設定アプリと共有メモリは使いません。`bin/linuxarm64/` へのビルドはできますが、ARM64 の実機では試していません。

ドライバーは Linux 用の SteamVR ドライバー（`bin/linux64/driver_roy_finger_smoother.so`。64ビット ARM でビルドした場合は `bin/linuxarm64/`）としてもビルドできます。Linux には設定アプリがないため、ドライバーが `config.json` を直接読み込みます。必要なもの: CMake 3.20 以上と C++17 に対応したコンパイラー（GCC または Clang）。

```sh
cmake -S driver -B driver/build -DCMAKE_BUILD_TYPE=Release
cmake --build driver/build
~/.local/share/Steam/steamapps/common/SteamVR/bin/vrpathreg.sh adddriver "$PWD/driver/build/roy_finger_smoother"
# 元に戻すとき: vrpathreg.sh removedriver "$PWD/driver/build/roy_finger_smoother"
```

登録したら SteamVR を再起動します。設定は `$XDG_CONFIG_HOME/RoyFingerSmoother/config.json`（既定では `~/.config/RoyFingerSmoother/config.json`）から読み込みます。形式は Windows 版と同じです。SteamVR の起動時にこのファイルがなければ、ドライバーが組み込みの既定値（プリセット **強め** と同じ値、左右両方）を書き込むので、それを編集できます。既にあるファイルを置き換えることはありません。各項目の意味は [使い方](#使い方) を参照してください。SteamVR の実行中、ドライバーは約1秒ごとにファイルを確認し、変更をすぐに反映します。書かれていない項目は組み込みの既定値になり、ファイルを解析できないときは今の設定のままです。ログは `~/.local/share/Steam/logs/vrserver.txt` に出力されます。

ドライバーと設定アプリの内部の仕組みは [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)（英語）で説明しています。

## ライセンス

[MIT](LICENSE)。第三者のコンポーネント（OpenVR SDK、JSON for Modern C++、MinHook）については [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) を参照してください。
