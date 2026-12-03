# Mediatorの性能比較

[English](README.md)

## ケース別の測定結果

Windows 11 x64とIntel Core Ultra 7 258V上でBenchmarkDotNet 0.15.8を使い、Releaseビルド、既定のJIT、ワークステーションGCで測定しました。各表は対象ランタイム内の正順と逆順の未丸め値をライブラリごとに等重みで平均した結果です。時間はマイクロ秒へ換算せずすべて ns/op で示し、最終平均のみ小数第2位で最近接偶数へ丸めています。割り当て量は B/op で端数を保持し、比較対象に含まれない Notification の `Immediate.Handlers` は実測ゼロと区別して `N/A` としています。

### .NET 10.0.14

| ケース | Zendiator 1.1.0 | Immediate.Handlers 4.3.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
|---|---:|---:|---:|---:|---:|---:|
| Send / Behavior 0 | 1.87 ns/op / 0 B/op | 9.66 ns/op / 0 B/op | 42.16 ns/op / 200 B/op | 45.89 ns/op / 64 B/op | 30.70 ns/op / 0 B/op | 31.71 ns/op / 0 B/op |
| Send / Behavior 5 | 6.01 ns/op / 0 B/op | 17.00 ns/op / 0 B/op | 151.57 ns/op / 1,016 B/op | 94.64 ns/op / 544 B/op | 39.08 ns/op / 0 B/op | 170.68 ns/op / 0 B/op |
| 同一スコープで再取得してSend / Behavior 0 | 32.15 ns/op / 0 B/op | 40.69 ns/op / 0 B/op | 67.86 ns/op / 200 B/op | 86.95 ns/op / 64 B/op | 56.11 ns/op / 0 B/op | 68.23 ns/op / 0 B/op |
| 同一スコープで再取得してSend / Behavior 5 | 45.08 ns/op / 0 B/op | 56.56 ns/op / 0 B/op | 188.21 ns/op / 1,016 B/op | 140.23 ns/op / 544 B/op | 68.84 ns/op / 0 B/op | 209.52 ns/op / 0 B/op |
| 新規スコープで1回Sendして破棄 / Behavior 5 | 111.88 ns/op / 560 B/op | 138.90 ns/op / 568 B/op | 301.72 ns/op / 1,400 B/op | 207.96 ns/op / 920 B/op | 768.95 ns/op / 1,712 B/op | 413.59 ns/op / 856 B/op |
| Notification / 16 subscribers / 同期 | 132.19 ns/op / 0 B/op | N/A | 1,259.98 ns/op / 4,784 B/op | 215.36 ns/op / 0 B/op | 183.59 ns/op / 0 B/op | 854.54 ns/op / 0 B/op |
| Stream 1,024件 / Behavior 5 / 同期 | 13,413.96 ns/op / 928 B/op | 111,922.76 ns/op / 1,105 B/op | 200,448.54 ns/op / 3,594 B/op | 119,618.27 ns/op / 1,690 B/op | 110,877.93 ns/op / 1,105 B/op | 123,011.08 ns/op / 1,808 B/op |
| Stream 1,024件 / Behavior 5 / 非同期 | 162,633.40 ns/op / 1,586 B/op | 278,679.04 ns/op / 1,754 B/op | 563,010.41 ns/op / 4,725 B/op | 266,700.60 ns/op / 2,339 B/op | 268,451.37 ns/op / 1,755 B/op | 357,104.59 ns/op / 2,538.5 B/op |
| Stream途中終了 / 16件入力 / Behavior 5 / 同期 | 316.08 ns/op / 928 B/op | 337.91 ns/op / 1,104 B/op | 975.99 ns/op / 3,592 B/op | 440.55 ns/op / 1,688 B/op | 373.98 ns/op / 1,104 B/op | 770.00 ns/op / 1,808 B/op |
| Stream途中終了 / 16件入力 / Behavior 5 / 非同期 | 2,168.64 ns/op / 1,256 B/op | 2,486.98 ns/op / 1,752 B/op | 3,783.40 ns/op / 4,720 B/op | 2,625.07 ns/op / 2,336 B/op | 2,529.56 ns/op / 1,752 B/op | 3,207.54 ns/op / 2,536 B/op |
| Behavior短絡 / 3段 / 繰り返し | 4.36 ns/op / 0 B/op | 4.91 ns/op / 0 B/op | 94.39 ns/op / 704 B/op | 60.59 ns/op / 496 B/op | 31.61 ns/op / 0 B/op | 61.55 ns/op / 384 B/op |
| 非同期Hook成功 / 初回 | 873.76 ns/op / 448 B/op | 1,350.41 ns/op / 504 B/op | 1,308.76 ns/op / 1,352 B/op | 1,450.38 ns/op / 872 B/op | 1,124.43 ns/op / 560 B/op | 1,882.40 ns/op / 856 B/op |
| 非同期Hook成功 / 繰り返し | 31.83 ns/op / 0 B/op | 50.42 ns/op / 0 B/op | 553.02 ns/op / 944 B/op | 517.12 ns/op / 496 B/op | 68.40 ns/op / 0 B/op | 539.21 ns/op / 480 B/op |
| 非同期Hook失敗 / 初回・外側 | 4,808.26 ns/op / 1,680 B/op | 9,587.27 ns/op / 3,808 B/op | 8,985.56 ns/op / 3,416 B/op | 8,469.66 ns/op / 3,216 B/op | 7,950.47 ns/op / 2,968 B/op | 12,027.94 ns/op / 4,872 B/op |

### .NET 11.0.0

| ケース | Zendiator 1.1.0 | Immediate.Handlers 4.3.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
|---|---:|---:|---:|---:|---:|---:|
| Send / Behavior 0 | 1.35 ns/op / 0 B/op | 8.96 ns/op / 0 B/op | 42.52 ns/op / 192 B/op | 43.23 ns/op / 56 B/op | 32.66 ns/op / 0 B/op | 33.47 ns/op / 0 B/op |
| Send / Behavior 5 | 5.58 ns/op / 0 B/op | 17.68 ns/op / 0 B/op | 146.31 ns/op / 968 B/op | 91.60 ns/op / 496 B/op | 38.47 ns/op / 0 B/op | 172.07 ns/op / 0 B/op |
| 同一スコープで再取得してSend / Behavior 0 | 32.86 ns/op / 0 B/op | 40.55 ns/op / 0 B/op | 66.94 ns/op / 192 B/op | 74.63 ns/op / 56 B/op | 62.51 ns/op / 0 B/op | 67.78 ns/op / 0 B/op |
| 同一スコープで再取得してSend / Behavior 5 | 35.33 ns/op / 0 B/op | 53.23 ns/op / 0 B/op | 189.44 ns/op / 968 B/op | 132.93 ns/op / 496 B/op | 68.89 ns/op / 0 B/op | 207.55 ns/op / 0 B/op |
| 新規スコープで1回Sendして破棄 / Behavior 5 | 121.99 ns/op / 560 B/op | 151.55 ns/op / 568 B/op | 261.59 ns/op / 1,352 B/op | 223.52 ns/op / 872 B/op | 641.77 ns/op / 1,712 B/op | 476.41 ns/op / 856 B/op |
| Notification / 16 subscribers / 同期 | 153.33 ns/op / 0 B/op | N/A | 1,214.13 ns/op / 4,392 B/op | 268.13 ns/op / 0 B/op | 225.49 ns/op / 0 B/op | 932.03 ns/op / 0 B/op |
| Stream 1,024件 / Behavior 5 / 同期 | 15,538.17 ns/op / 928 B/op | 122,330.49 ns/op / 1,104.25 B/op | 238,457.20 ns/op / 3,498.25 B/op | 121,508.98 ns/op / 1,641 B/op | 117,097.23 ns/op / 1,105.25 B/op | 137,755.77 ns/op / 1,768.5 B/op |
| Stream 1,024件 / Behavior 5 / 非同期 | 187,657.38 ns/op / 1,577.5 B/op | 348,293.26 ns/op / 1,754.75 B/op | 612,796.47 ns/op / 4,630 B/op | 354,806.01 ns/op / 2,292 B/op | 330,466.29 ns/op / 1,757.25 B/op | 373,062.62 ns/op / 2,499.25 B/op |
| Stream途中終了 / 16件入力 / Behavior 5 / 同期 | 318.41 ns/op / 928 B/op | 357.92 ns/op / 1,104 B/op | 925.93 ns/op / 3,496 B/op | 455.65 ns/op / 1,640 B/op | 357.40 ns/op / 1,104 B/op | 728.46 ns/op / 1,768 B/op |
| Stream途中終了 / 16件入力 / Behavior 5 / 非同期 | 3,579.32 ns/op / 1,256 B/op | 4,168.22 ns/op / 1,752 B/op | 5,763.09 ns/op / 4,624 B/op | 4,444.29 ns/op / 2,288 B/op | 4,463.59 ns/op / 1,752 B/op | 4,868.46 ns/op / 2,496 B/op |
| Behavior短絡 / 3段 / 繰り返し | 4.62 ns/op / 0 B/op | 5.55 ns/op / 0 B/op | 102.27 ns/op / 672 B/op | 65.81 ns/op / 464 B/op | 34.39 ns/op / 0 B/op | 72.17 ns/op / 360 B/op |
| 非同期Hook成功 / 初回 | 947.91 ns/op / 448 B/op | 1,063.97 ns/op / 504 B/op | 1,454.53 ns/op / 1,312 B/op | 1,268.92 ns/op / 776 B/op | 1,207.28 ns/op / 560 B/op | 1,409.94 ns/op / 824 B/op |
| 非同期Hook成功 / 繰り返し | 38.51 ns/op / 0 B/op | 53.78 ns/op / 0 B/op | 667.17 ns/op / 912 B/op | 591.66 ns/op / 464 B/op | 78.57 ns/op / 0 B/op | 621.67 ns/op / 456 B/op |
| 非同期Hook失敗 / 初回・外側 | 5,592.44 ns/op / 1,850 B/op | 10,048.00 ns/op / 3,808 B/op | 8,483.61 ns/op / 3,352 B/op | 7,438.69 ns/op / 3,184 B/op | 7,456.74 ns/op / 2,968 B/op | 12,106.60 ns/op / 4,848 B/op |

[1.1.0の未丸め測定結果と来歴データ（JSON）](../docs/benchmarks/1.1.0/comparison.json)・[1.1.0公開データディレクトリ](../docs/benchmarks/1.1.0/)・[1.0.1の測定順ごとの結果と99.9%信頼区間（CSV）](results/f2973af-representative-summary.csv)・[1.0.0の再測定結果（CSV）](results/8140637-allocation-baseline.csv)

## 測定の来歴と解釈

1.1.0の比較は採用候補 `290b7a5737f1d20e323444fd51481df0f79c44b5` のソースビルドだけを測った値を使い、別扱いの候補 `3038aad` の結果は含めていません。2つのランタイム、2つの順序、14のケースで計56の方向別セルがあり、ライブラリ別の値は332件です。原本レポートはアーカイブ473件と新しい完了分71件の計544件でSHA-256を確かめています。

56セルのうち45セルは同じ候補 `290b7a57` を測った前の `r7` 実行の結果をそのまま使っています。.NET 11.0.0 逆順の10セルは `r7` の初回とあとの追試を等重みで平均しました。残る1セルは .NET 11.0.0 正順の `Stream途中終了 / 16件入力 / Behavior 5 / 同期` で、初回と追試の両方を新しく測っています。

新しく測った .NET 11.0.0 正順の `Stream途中終了 / 16件入力 / Behavior 5 / 同期` の初回では、まず初期連番 58 の `Immediate.Handlers` と初期連番 61 の `Zendiator` の2つを実行し、そのあとで残りの4ライブラリを実行しました。この初回での6ライブラリの並びは元の `r7` 正順と異なります。追試では6つすべてに元の正順の並びを使い、初回と追試の2回をライブラリごとに等重みで平均しました。

前の `r7` 実行とあとの実行は同じソースからビルドしていますが、ビルドが別なのでDLLのハッシュは同じではありません。10セルは異なる実行の値をまとめたものであり、元の `r7` 実行を完了したことにはなりません。またBenchmarkDotNetはライブラリとケースの組ごとに別のプロセスで測るため、99.9%信頼区間や標準誤差などの不確かさは各ジョブの観測に付きます。

表の値と順位は丸める前の平均に基づく点推定値です。個々のジョブの99.9%信頼区間は重なることがあるため、別のビルドや複数の実行を合わせた平均値だけでは統計的な有意差を示せず、有意性を確かめるには別の検定が必要です。

## 測定に含めた処理

どのケースでも、サービスの登録とDIプロバイダーの構築は計測前に済ませています。5段のSendでZendiatorが呼ぶのは、受け取ったリクエストをそのまま返す同期Beforeフック5つです。スコープの作成やMediatorの再取得を明記したケース以外は、取得済みのMediatorを使います。短絡のケースでは先頭のミドルウェアが結果を返すため、ハンドラーは実行されません。非同期フックのケースでは各フックが同期的に完了します。初回の測定時間には、作成済みのスコープからMediatorを取得する時間も含みます。

ストリームの全件列挙では1,024件を読みます。途中終了では入力16件のうち最初の1件を読み、列挙子を破棄するまでを測ります。Zendiatorは名前付きのカーソルを5段のミドルウェアで転送します。比較先はコンパイラが生成したイテレーターを使い、各段で列挙して `yield` します。表の時間には、こうした入力の実装の違いも表れています。非同期入力では全ライブラリが各要素で1回 `Task.Yield()` を実行します。Zendiatorでは入力カーソルの非同期メソッドに1.0.0から利用できる `[GeneratePooledProducer]` を指定しています。[実装例](../docs/pooled-producer.md)

## 手元で測定する

測定環境はWindows 11 x64、.NET SDK 10.0.404と.NET 10.0.14、.NET SDK 11.0.100と.NET 11.0.0、BenchmarkDotNet 0.15.8です。Releaseビルド、既定のJIT、ワークステーションGCを使い、論理プロセッサを1つに固定しました。ライブラリと処理の組み合わせ83通りをそれぞれ別のプロセスで実行し、20回のウォームアップ後に12回測定しました。1回の反復時間の設定は500 msです。

Python 3と上記の.NET SDK、ランタイムを用意してください。Gitの作業ツリーに未コミットの変更や未追跡ファイルがない状態で、リポジトリのルートから[代表ケース](representative.json)を正順・逆順で1回ずつ実行します。出力先にはリポジトリの外にある未使用のディレクトリを指定してください。

```powershell
$driver = 'benchmarks/Zendiator.UseCaseBenchmarks/run_interleaved.py'
$matrix = 'benchmarks/representative.json'
python $driver --group custom --matrix $matrix --expect-sdk 10.0.404 --output ../zendiator-forward
python $driver --group custom --matrix $matrix --expect-sdk 10.0.404 --output ../zendiator-reverse --reverse
```

.NET 11 で測定する場合は、別の計測用チェックアウトを用意して `global.json` で SDK 11.0.100 を選び、その変更だけをローカルにコミットしてから `--runtime 11.0.0 --expect-sdk 11.0.100` を指定します。`run_interleaved.py` は作業ツリーに未コミットの変更や未追跡ファイルがあると開始前に停止するため、変更を残さないでください。どちらのランタイムでも、コミット済みのロックファイルに従ってパッケージを復元します。中断した測定を再開するには、元のコマンドに `--resume` を加えます。

このコマンドはチェックアウトしたコードを新しく測ります。1.1.0の公開表をどう組み立てたかは[測定の来歴と解釈](#測定の来歴と解釈)と[1.1.0の比較データ（JSON）](../docs/benchmarks/1.1.0/comparison.json)にまとめました。1.0.1の測定には、パッケージのバージョンを更新する前に、リリースに含まれる本体とソースジェネレーターのコードを使いました。[測定に使ったソース](https://github.com/Htkym/zendiator/commit/f2973af7aba8726147a7481961f69f424cae3a78)・[1.0.1の測定結果](results/f2973af-representative-summary.csv)・[1.0.0リリース前の測定結果](results/0d53c53-representative-summary.csv)

## Union の比較を実行する

`benchmarks/UnionComparison` にある `global.json` で .NET 11 SDK が選ばれます。.NET 11.0.0 を用意したうえで、`benchmarks/UnionComparison` ディレクトリから実行します。

```powershell
dotnet run -c Release -- --filter '*' --artifacts ../../../zendiator-union --exporters json
```

既定ではプロジェクト参照を使います。パッケージを測定する場合は、`ZENDIATOR_BENCH_PACKAGE_FEED` に平置きまたは階層型の NuGet ディレクトリか、NuGet v3 サービスインデックスの HTTPS URL を設定します。`ZENDIATOR_BENCH_PACKAGE_VERSION` には測定するバージョンを指定します。ビルド時にそのフィードから Zendiator の2つのパッケージを取得し、復元されたパッケージと SHA-256 が一致することを確認します。[NuGet パッケージの取得](https://learn.microsoft.com/ja-jp/dotnet/core/tools/dotnet-package-download)
