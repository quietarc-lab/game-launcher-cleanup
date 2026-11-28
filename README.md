# Game Launcher Cleanup

ゲーム終了後に、指定した公式ランチャーへ通常の終了要求を送るWindows用補助ツールです。

## 現在の動作

- 公式ランチャーをこのツールから起動します。
- ゲーム本体を直接起動しません。
- ゲーム本体のプロセスが一度現れ、15秒間終了状態になった後にだけランチャーへ終了要求を送ります。
- 既に開いていた同じ公式ランチャーも終了対象です。
- 通常終了要求から10秒後も残っているプロセスは強制終了しません。
- 成功・失敗は `%LOCALAPPDATA%\GameLauncherCleanup\logs` に日別で記録します。
- 起動には管理者確認が1回必要です。ゲーム本体・公式ランチャーのファイルは変更しません。
- `--auto-start` を付けた場合だけ、ブルアカまたはアークナイツの公式ランチャーをアクセシビリティ公開モードで起動し、UI Automationで開始を最大1回試行します。対象要素が曖昧・未公開・時間切れの場合は操作せず、手動開始へ戻します。候補の再確認間隔は250msです。
- `--auto-start` はEndfieldでは使用できず、`--dry-run`とは併用できません。通常モードでは開始ボタンを自動操作しません。

## 起動方法

実行ファイルと `profiles.json` を同じフォルダーに置き、次のように起動します。

```text
GameSessionLauncher.exe --profile bluearchive
GameSessionLauncher.exe --profile arknights
GameSessionLauncher.exe --profile endfield
GameSessionLauncher.exe --profile bluearchive --auto-start
GameSessionLauncher.exe --profile arknights --auto-start
```

終了要求を送らずに検知だけ確認する場合は、`--dry-run` を追加します。

```text
GameSessionLauncher.exe --profile bluearchive --dry-run
```

## 現在の導入段階

実装と設定は3本分用意しています。`--auto-start` はブルーアーカイブとアークナイツだけが対象で、両タイトルの直接起動・Steam経由の開始クリック省略・通常終了・既存ランチャー終了監視を確認済みです。Endfieldには追加しません。

## ビルド

Windows標準の.NET Framework 4.8付属コンパイラを使います。追加のSDKやランタイムは不要です。

```powershell
.\build.ps1
.\tests\StaticVerification.ps1
```

生成物は `dist` に出力されます。

## 戻し方

補助ツールを使わない場合は、作成したショートカットを削除するだけです。ゲーム本体や公式ランチャーは変更していないため、個別のアンインストールはありません。
