# Zendiator のベンチマーク

[English](README.md) · [2.1.0 の測定結果](../docs/benchmarks/2.1.0/report.ja.md) · [全ペアの測定値](../docs/benchmarks/2.1.0/measurements.json)

## バージョン 2.1.0 と 2.0.0 の比較

Windows x64 で .NET SDK 11.0.100 と .NET ランタイム 10.0.16、11.0.0 を使います。各ランタイムで同じ上限を適用し、結果を別々に集計します。リポジトリのルートから実行し、CPU を使う他の処理が並行している場合はその条件も記録してください。比較対象は `v2.0.0` のクリーンなチェックアウトです。出力先には新しいディレクトリを指定します。

```powershell
git worktree add --detach ../zendiator-base v2.0.0
foreach ($framework in 'net10.0', 'net11.0') {
    $out = "../zendiator-pairs-$framework"
    ./benchmarks/Zendiator.V21Benchmarks/Run.ps1 -Framework $framework -BaselineRoot ../zendiator-base -OutputDir $out
    python -I -B ./benchmarks/Zendiator.V21Benchmarks/analyze.py $out
}
```

動作だけを確かめる場合は、`Run.ps1` に `-ValidateOnly` を追加し、集計は省きます。共通の 14 ケースと Pub/Sub の 8 ケースを検査します。本測定は 8 ペアです。`builds.json` にコミットと DLL のハッシュ、`samples.csv` に各回の計測値、各プロセスの JSON にウォームアップと割り当ての分布を記録します。`analyze.py` は DLL のハッシュと測定値を照合し、各項目の中央値と目標の達成状況を `measurements.json` にまとめます。

[入力 Union の生成と送信](Zendiator.V21Benchmarks/GeneratedUnionChecks.cs) を調べるには、2.1.0 側の測定プログラムに `--generated-unions` を指定します。登録方式と属性方式について、それぞれ 1,600 万回、左右のケースを交互に使い、毎回異なる値で生成して `Send` を呼びます。合計は各方式とも −16,000,000 です。既存の手書き Union の計測では、作成済みの入力を使います。

```powershell
foreach ($framework in 'net10.0', 'net11.0') {
    dotnet "../zendiator-pairs-$framework/candidate/bin/Zendiator.V21Benchmarks/release/Zendiator.V21Benchmarks.dll" --generated-unions
}
```

## Zendiator 2.0.0 と他の .NET メディエーターの性能比較

[English](README.md) · [リリース時の測定結果](../docs/benchmarks/2.0.0/report.md) · [各回の測定値とビルドのハッシュ](../docs/benchmarks/2.0.0/comparison.json) · [測定項目の定義](representative.json)

.NET 10 と .NET 11 の両方で、Zendiator は全 14 項目の平均処理時間が最短、メモリの割り当て量が最小（同率を含む）でした。今回の実装と測定環境での結果です。わずかな差は実行ごとのばらつきに含まれる場合があります。

## 項目別の測定結果

各セルは 1 操作あたりの平均時間とマネージドメモリの割り当て量です。0 より大きく 0.01 B/op に満たない値は `<0.01 B` と表示しました。横線は Immediate.Handlers に対応する通知処理がないことを示します。

Windows 11 x64、Intel Core Ultra 7 258V、BenchmarkDotNet 0.15.8、Release ビルド、既定の JIT、ワークステーション GC で測定しました。この端末の高性能コア 4 個にあたる論理 CPU 0 ～ 3 を全ライブラリに割り当てました。ライブラリの実行順を交互に入れ替え、各項目を別プロセスで 6 回ずつ測定しました。

### .NET 11.0.1

| 測定項目 | Zendiator 2.0.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync、ミドルウェアなし | 0.88 ns / 0 B | 7.94 ns / 0 B | 37.01 ns / 192 B | 38.96 ns / 56 B | 30.12 ns / 0 B | 28.41 ns / 0 B |
| SendAsync、5 段 | 3.30 ns / 0 B | 16.28 ns / 0 B | 132.83 ns / 968 B | 83.07 ns / 496 B | 35.69 ns / 0 B | 160.17 ns / 0 B |
| 同一スコープで再取得して送信、0 段 | 26.17 ns / 0 B | 32.91 ns / 0 B | 57.72 ns / 192 B | 67.90 ns / 56 B | 52.09 ns / 0 B | 55.92 ns / 0 B |
| 同一スコープで再取得して送信、5 段 | 27.20 ns / 0 B | 37.80 ns / 0 B | 162.10 ns / 968 B | 109.31 ns / 496 B | 62.06 ns / 0 B | 178.35 ns / 0 B |
| スコープを作成し、1 回送信して破棄、5 段 | 72.13 ns / 344 B | 122.77 ns / 568 B | 208.33 ns / 1,352 B | 182.54 ns / 872 B | 575.52 ns / 1,712 B | 418.51 ns / 856 B |
| PublishAsync、16 件の購読処理が同期完了 | 137.92 ns / 0 B | — | 865.21 ns / 4,392 B | 194.85 ns / 0 B | 158.16 ns / 0 B | 676.41 ns / 0 B |
| 同期ストリームを 1,024 件列挙、5 段 | 11,159.61 ns / 0 B | 88,736.20 ns / 1,104 B | 182,763.90 ns / 3,496 B | 89,633.34 ns / 1,640 B | 89,389.39 ns / 1,104 B | 106,101.77 ns / 1,768 B |
| 非同期ストリームを 1,024 件列挙、5 段 | 325,638.50 ns / 0 B | 603,249.68 ns / 1,584 B | 1,003,522.19 ns / 4,456 B | 615,719.04 ns / 2,120 B | 622,308.34 ns / 1,584 B | 685,413.60 ns / 2,328 B |
| 同期ストリームを 16 件中 1 件で終了、5 段 | 86.19 ns / 0 B | 269.65 ns / 1,104 B | 733.42 ns / 3,496 B | 351.81 ns / 1,640 B | 288.06 ns / 1,104 B | 565.40 ns / 1,768 B |
| 非同期ストリームを 16 件中 1 件で終了、5 段 | 838.89 ns / <0.01 B | 1,651.38 ns / 1,582.49 B | 2,879.64 ns / 4,441.13 B | 1,845.67 ns / 2,117.69 B | 1,737.02 ns / 1,581.75 B | 2,413.07 ns / 2,323.31 B |
| 3 段中の最初で短絡、繰り返し | 1.55 ns / 0 B | 4.52 ns / 0 B | 88.04 ns / 552 B | 79.43 ns / 320 B | 28.74 ns / 0 B | 107.48 ns / 288 B |
| 非同期フック成功、スコープ内の初回 | 666.34 ns / 792 B | 775.06 ns / 864 B | 1,425.54 ns / 1,616 B | 885.73 ns / 1,136 B | 871.09 ns / 920 B | 782.75 ns / 1,128 B |
| 非同期フック成功、繰り返し | 21.94 ns / 0 B | 43.63 ns / 0 B | 166.40 ns / 768 B | 116.28 ns / 320 B | 59.85 ns / 0 B | 188.10 ns / 360 B |
| 非同期フックの最外段で失敗、初回 | 5,831.22 ns / 2,032 B | 8,334.93 ns / 4,168.24 B | 7,221.68 ns / 3,712.19 B | 6,182.15 ns / 3,544.13 B | 6,253.78 ns / 3,328 B | 9,810.03 ns / 5,208.29 B |

### .NET 10.0.16

| 測定項目 | Zendiator 2.0.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync、ミドルウェアなし | 1.35 ns / 0 B | 8.71 ns / 0 B | 40.57 ns / 200 B | 39.27 ns / 64 B | 29.68 ns / 0 B | 31.33 ns / 0 B |
| SendAsync、5 段 | 4.41 ns / 0 B | 17.61 ns / 0 B | 140.88 ns / 1,016 B | 92.41 ns / 544 B | 37.01 ns / 0 B | 158.79 ns / 0 B |
| 同一スコープで再取得して送信、0 段 | 25.85 ns / 0 B | 43.00 ns / 0 B | 61.53 ns / 200 B | 73.06 ns / 64 B | 54.44 ns / 0 B | 65.53 ns / 0 B |
| 同一スコープで再取得して送信、5 段 | 36.43 ns / 0 B | 50.75 ns / 0 B | 164.17 ns / 1,016 B | 123.96 ns / 544 B | 61.88 ns / 0 B | 194.36 ns / 0 B |
| スコープを作成し、1 回送信して破棄、5 段 | 76.13 ns / 344 B | 131.90 ns / 568 B | 243.15 ns / 1,400 B | 188.17 ns / 920 B | 555.31 ns / 1,712 B | 339.68 ns / 856 B |
| PublishAsync、16 件の購読処理が同期完了 | 147.52 ns / 0 B | — | 1,008.72 ns / 4,784 B | 201.63 ns / 0 B | 171.25 ns / 0 B | 763.86 ns / 0 B |
| 同期ストリームを 1,024 件列挙、5 段 | 12,508.21 ns / 0 B | 96,342.88 ns / 1,104 B | 190,204.46 ns / 3,592 B | 96,211.06 ns / 1,688 B | 102,458.69 ns / 1,104 B | 111,311.03 ns / 1,808 B |
| 非同期ストリームを 1,024 件列挙、5 段 | 223,023.18 ns / 7.01 B | 601,737.56 ns / 1,584 B | 980,682.99 ns / 4,552 B | 603,873.17 ns / 2,168 B | 598,397.77 ns / 1,584 B | 654,896.94 ns / 2,368 B |
| 同期ストリームを 16 件中 1 件で終了、5 段 | 96.12 ns / 0 B | 288.90 ns / 1,104 B | 801.41 ns / 3,592 B | 382.23 ns / 1,688 B | 315.43 ns / 1,104 B | 621.32 ns / 1,808 B |
| 非同期ストリームを 16 件中 1 件で終了、5 段 | 868.48 ns / <0.01 B | 1,575.52 ns / 1,583.22 B | 2,524.20 ns / 4,549.78 B | 1,764.81 ns / 2,167.04 B | 1,632.41 ns / 1,583.29 B | 2,069.56 ns / 2,366.94 B |
| 3 段中の最初で短絡、繰り返し | 2.08 ns / 0 B | 5.06 ns / 0 B | 95.93 ns / 584 B | 88.79 ns / 352 B | 30.10 ns / 0 B | 114.74 ns / 312 B |
| 非同期フック成功、スコープ内の初回 | 714.61 ns / 792 B | 755.98 ns / 864 B | 1,421.37 ns / 1,648 B | 1,241.47 ns / 1,168 B | 923.47 ns / 920 B | 1,262.34 ns / 1,152 B |
| 非同期フック成功、繰り返し | 25.37 ns / 0 B | 49.70 ns / 0 B | 177.18 ns / 800 B | 132.18 ns / 352 B | 69.88 ns / 0 B | 200.14 ns / 384 B |
| 非同期フックの最外段で失敗、初回 | 6,793.94 ns / 2,584 B | 9,505.66 ns / 4,168.24 B | 7,504.55 ns / 3,744.14 B | 6,993.67 ns / 3,576.18 B | 7,134.67 ns / 3,328 B | 10,898.67 ns / 5,232.28 B |

## 各項目で測定した処理

- **リクエスト**　DI コンテナーは測定前に構築します。`SendAsync` は取得済みのメディエーターを使い、同期的に完了します。5 段のケースでは同期の `Before` で 5 回入力を変換します。再取得の行では同じスコープからメディエーターを再び取得します。新規スコープの行ではスコープの作成、1 回の送信、破棄までを含めます。
- **通知**　`PublishAsync` が 16 件の購読処理を呼び、それぞれが同期的に完了します。
- **ストリーム**　1,024 件すべて、または 16 件中の先頭の 1 件を読み、列挙子を破棄するまでを測定します。非同期入力では要素ごとに `Task.Yield()` を実行します。Zendiator はイテレーターを再利用可能なカーソルに変換します。ほかのライブラリは各ライブラリの API とコンパイラが生成するイテレーターを使います。列挙側はすべて `ValueTask` のビルダーをプールします。生成したカーソルの結果は手書きの実装と照合します。
- **短絡**　3 段の先頭で結果を返し、ハンドラーが呼ばれないことを確認します。
- **非同期フック**　スコープ単位のフック 3 件とハンドラー 1 件が同期的に完了します。初回には作成済みのスコープから呼び出し先を取得する時間も含めます。初回の測定では 1 回の反復に 16,384 個のスコープを用意します。スコープの作成と破棄は測定区間の外です。失敗時は最外段の `Before` が例外を送出し、同じ段のエラー処理と終了処理が実行されます。ハンドラーは呼ばれません。

[フックの検証コード](HPeerComparison/HValidation.cs)で呼び出し順とインスタンスの同一性を確認できます。最外段の失敗時に生成されるインスタンス数は Zendiator が 1 個、MediatR と Foundatio が 3 個ずつ、ほかの 3 ライブラリは 4 個ずつです。[今回の DispatchR の登録方法](HPeerComparison/HAdapters.cs)では、別名での登録を介して最外段の同じインスタンスが測定区間の外で 2 回破棄されます。ほかのインスタンスは 1 回ずつ破棄されます。

メモリの測定にはワーカースレッドによる割り当ても含まれます。.NET 10 で非同期ストリームを全件列挙したとき、6 回のうち 1 回で 226 操作あたり 9,512 B を記録し、残りの 5 回は 0 B でした。[割り当て量の分析](../docs/benchmarks/2.0.0/report.md#how-to-interpret-zero-allocation)には全 6 回の結果と追加の調査内容を記載しています。

## 比較を再現する

Python 3.12 以降と、[測定時のコミット](https://github.com/Htkym/zendiator/commit/a5a86f0211db77f995681546ef5f4a0c1cbab2d5)をチェックアウトした未変更の作業ツリーを使います。リポジトリのルートから実行し、出力先には作業ツリーの外にある未使用のパスを指定してください。

| ランタイム | SDK | 測定回数 |
| --- | --- | ---: |
| .NET 11.0.1 | 11.0.101 | 498 |
| .NET 10.0.16 | 11.0.100 | 498 |

コマンドごとに `PATH` で対応する `dotnet` を選び、`dotnet --version` と `dotnet --list-runtimes` で確認します。実行計画だけを見る場合は `--dry-run` を付けてください。

```powershell
$driver = 'benchmarks/Zendiator.UseCaseBenchmarks/run_interleaved.py'
python $driver --paired --runtime 11.0.1 --affinity 0xF --output ../paired-11
python $driver --paired --runtime 10.0.16 --affinity 0xF --output ../paired-10
```

同じ性能のコアを使えるようにマスクを調整します。CPU を固定しない場合は `--affinity` を省略できます。ドライバーはプロセスの準備時と終了時に CPU の割り当てを確認します。SDK を変更する場合は `--expect-sdk` で指定します。ランタイムは指定したバージョンと一致する必要があります。

ドライバーはロックファイルに従って依存関係を復元し、比較用プロジェクトごとに BenchmarkDotNet の実行ファイルを 1 回ビルドします。動作を確認してから 83 通りの組み合わせを 6 回ずつ測定します。各プロセスでは 10 回のウォームアップ後に 12 回測定します。反復時間の設定は 125 ms です。初回フックの測定では呼び出し回数を固定します。

出力先に `paired.json`、実行順、プロセスの識別情報、バイナリのハッシュ、検証記録、ログが残ります。中断後は同じ引数に `--resume` を加えて再開します。項目ごとにビルドする場合は `--paired` と `--affinity` を両方外します。この方法では論理 CPU を 1 個に固定し、20 回のウォームアップ後に 12 回測定します。反復時間の設定は 500 ms です。逆順で測定する場合は別の出力先を指定し、`--reverse` を加えます。

## 実際に処理が中断する場合の時間と割り当て量を測る

[V2 の測定プログラム](Zendiator.V2Benchmarks/Program.cs)は .NET 10 と .NET 11 で動作します。`--allocations` を付けると、中断した処理を同じスレッドで再開して結果の合計値を検査します。引数なしで実行すると、スレッドプールを使って測定し、結果を CSV に出力します。151 ルートの構成、入力検証と応答の Union、リスナーがないときの計測負荷も対象です。

```powershell
$project = 'benchmarks/Zendiator.V2Benchmarks'
dotnet build $project -c Release
foreach ($framework in 'net10.0', 'net11.0') {
    dotnet "$project/bin/Release/$framework/Zendiator.V2Benchmarks.dll" --allocations
    dotnet "$project/bin/Release/$framework/Zendiator.V2Benchmarks.dll"
}
```

[割り当て量の検査](Zendiator.V2Benchmarks/AllocationChecks.cs) · [検査結果](../docs/benchmarks/2.0.0/allocations.csv) · [処理時間の測定値](../docs/benchmarks/2.0.0/probes.csv)

## Union の呼び出しを比較する

[Union の比較](UnionComparison/UnionBenchmarks.cs)は上記の 14 項目とは別に実行します。.NET 11 SDK とランタイム 11.0.0 を用意し、`benchmarks/UnionComparison` ディレクトリから実行してください。

```powershell
dotnet run -c Release -- --filter '*' --artifacts ../../../zendiator-union --exporters json
```

既定ではプロジェクト参照を使います。パッケージを測定する場合は `ZENDIATOR_BENCH_PACKAGE_VERSION` にバージョンを指定し、`ZENDIATOR_BENCH_PACKAGE_FEED` に NuGet ディレクトリか HTTPS の v3 サービスインデックスを指定します。ビルド時にフィードからパッケージを取得し、復元したアーカイブと SHA-256 が一致することを確認します。

## 過去の測定結果

[1.1.0](../docs/benchmarks/1.1.0/comparison.json) · [1.0.1](results/f2973af-representative-summary.csv) · [1.0.0 の対照測定](results/8140637-allocation-baseline.csv) · [1.0.0 のリリース前](results/0d53c53-representative-summary.csv)
