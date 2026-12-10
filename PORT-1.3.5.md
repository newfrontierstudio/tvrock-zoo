# Hermes → TVRock Zoo 1.3.5 移植インベントリ

## 移植したもの

| Hermes 変更 | 取り込み元 | Zoo 1.3.5 での扱い |
|---|---|---|
| Rust評価ワーカー | canonical work/src/main.rs（2026-12-10 12:52 JST、SHA-256先頭 8C4D0488210D）と Cargo.toml / Cargo.lock | QuantumWorker 0.9.1。バックアップが読めない場合のデータ保全と、C#に返す専用エラーを追加。出荷構成の比較モードは継続。 |
| JSON復旧 | canonical work/src/main.rs と Hermes nfs-core/DurableJson.cs（2026-11-14 17:52 JST、CF118F75D15D） | 共通C#保存処理と主要な設定・おすすめ・番組表の入出力に適用。残存する一時ファイルは読み込みの対象外。 |
| 録画状態の保護 | Hermes zoostudio-app/IndependentScheduler.cs（2026-12-10 12:57 JST、4688C5EAC280） | 録画時間帯の手動無効化を止め、時刻変更は送信直前にTVRockの予約を再照合する。 |
| 操作・状態表示 | Zoo既存のFlat UIとオーバーレイスクロールバー | おすすめ更新ボタンの強調と録画時間帯の状態表示をZoo側で追加。 |

## 移植しなかったもの

| Hermes 変更 | 理由 |
|---|---|
| 独立録画の再開、受信経路 | TVRockが録画を担当。実際の録画中断と再開をZooから確認する経路は未検証。 |
| WebView2画面の全面置換、Studio共有UIの変更 | Zooのネイティブ画面とTVRock向けのWebView2を維持。今回の見た目の変更はZooの画面に限定。 |

インストーラーのビルド・ゲート検査は、既存成果物と重ならない出力先に対して別途行う。
