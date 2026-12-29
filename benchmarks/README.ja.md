# Zendiator のベンチマーク

[English](README.md) · [2.2.0 の比較データ](../docs/benchmarks/2.2.0/comparison.json) · [直接呼び出しとイテレーターの測定手順](../docs/benchmarks/2.2.0/direct.md)

## バージョン 2.1.0 と 2.0.0 の比較

[.NET 10 の結果](../docs/benchmarks/2.1.0/report-net10.ja.md) · [測定値](../docs/benchmarks/2.1.0/measurements-net10.json) · [.NET 11 の結果](../docs/benchmarks/2.1.0/report.ja.md) · [測定値](../docs/benchmarks/2.1.0/measurements.json)

Windows x64 で .NET SDK 11.0.100 と .NET ランタイム 10.0.16、11.0.0 を使います。各ランタイムで同じ上限を適用し、結果を別々に集計します。CPU を使う他の処理が並行している場合は、その条件も記録してください。`v2.1.0` をチェックアウトしたクリーンな作業ツリーのルートで、次のコマンドを実行します。比較用の `v2.0.0` には別の作業ツリーを使います。出力先には新しいディレクトリを指定します。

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

2.1.0 の主な測定では、他の処理も動いていた Windows 上で両版の優先度を `High` にそろえました。上のスクリプトは既定の優先度で動きます。優先度を再現するには、`Run.ps1` を作業ツリーの外にコピーし、`-CandidateRoot .` を指定して使います。コピーの `dotnet build` には `./benchmarks/Zendiator.V21Benchmarks/Zendiator.V21Benchmarks.csproj` を指定し、`$json = dotnet …` の行と直後の終了コード検査を次のように置き換えてください。Union は同じ起動条件で 2.1.0 の DLL に `--generated-unions` を付け、別々のプロセスで 8 回測定します。後述の 6 ライブラリの比較には専用の BenchmarkDotNet ドライバーを使います。

```powershell
$log = "$out/$pair-$name.out"
$parameters = '"{0}" {1}' -f $builds[$name].Binary, ($arguments -join ' ')
$process = Start-Process -FilePath dotnet -ArgumentList $parameters -WindowStyle Hidden `
    -PassThru -RedirectStandardOutput $log -RedirectStandardError "$out/$pair-$name.err"
try {
    $process.PriorityClass = 'High'
    if ($process.PriorityClass -ne 'High') { throw 'Priority was not set.' }
    $process.WaitForExit()
    if ($process.ExitCode) { throw "Pair $pair failed for $name." }
    $json = Get-Content -Raw -LiteralPath $log
} finally {
    $process.Dispose()
}
```

## Zendiator 2.2.0 と他の .NET メディエーターの性能比較

[English](README.md) · [2.1.0 の結果](../docs/benchmarks/2.1.0/report.ja.md) · [各回の測定値とビルドのハッシュ](../docs/benchmarks/2.2.0/comparison.json) · [測定項目の定義](representative.json)

Zendiator 2.2.0 は .NET 10 と .NET 11 のどちらでも、比較した 14 項目すべてで平均処理時間が最短でした。割り当て量も全項目で最小で、各ランタイムとも 7 項目が同率でした。測定中に同じ端末で別の処理も動いていたため、小さな差の解釈には注意が必要です。

## 項目別の測定結果

各セルは 1 操作あたりの平均時間とマネージドメモリの割り当て量です。0 より大きく 0.01 B/op に満たない値は `<0.01 B` と表示しました。横線は Immediate.Handlers に対応する通知処理がないことを示します。† は丸める前の割り当て量が同率最小だったライブラリです。

Windows 11 x64、Intel Core Ultra 7 258V、BenchmarkDotNet 0.15.8、Release ビルド、既定の JIT、ワークステーション GC で測定しました。この端末の高性能コア 4 個にあたる論理 CPU 0 ～ 3 を全ライブラリに割り当てました。ライブラリの実行順を交互に入れ替え、各項目を別プロセスで 6 回ずつ測定しました。

### .NET 11.0.1

| 測定項目 | Zendiator 2.2.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync、ミドルウェアなし | 1.02 ns / 0 B† | 9.59 ns / 0 B† | 44.09 ns / 192 B | 46.35 ns / 56 B | 34.20 ns / 0 B† | 33.92 ns / 0 B† |
| SendAsync、5 段 | 3.92 ns / 0 B† | 16.91 ns / 0 B† | 166.26 ns / 968 B | 99.26 ns / 496 B | 40.71 ns / 0 B† | 173.83 ns / 0 B† |
| 同一スコープで再取得して送信、0 段 | 28.81 ns / 0 B† | 40.31 ns / 0 B† | 76.01 ns / 192 B | 79.00 ns / 56 B | 62.83 ns / 0 B† | 74.82 ns / 0 B† |
| 同一スコープで再取得して送信、5 段 | 34.97 ns / 0 B† | 49.81 ns / 0 B† | 227.80 ns / 968 B | 148.92 ns / 496 B | 76.23 ns / 0 B† | 250.83 ns / 0 B† |
| スコープを作成し、1 回送信して破棄、5 段 | 123.58 ns / 344 B | 166.08 ns / 568 B | 365.93 ns / 1,352 B | 258.87 ns / 872 B | 746.81 ns / 1,712 B | 627.50 ns / 856 B |
| PublishAsync、16 件の購読処理が同期完了 | 186.60 ns / 0 B† | — | 1,114.61 ns / 4,392 B | 285.43 ns / 0 B† | 251.40 ns / 0 B† | 922.69 ns / 0 B† |
| 同期ストリームを 1,024 件列挙、5 段 | 31,935.04 ns / 0 B | 113,862.93 ns / 1,104 B | 234,686.89 ns / 3,496 B | 119,142.20 ns / 1,640 B | 125,101.82 ns / 1,104 B | 131,144.05 ns / 1,768 B |
| 非同期ストリームを 1,024 件列挙、5 段 | 481,391.85 ns / 1.71 B | 829,162.13 ns / 1,584 B | 1,364,223.72 ns / 4,456 B | 892,390.52 ns / 2,120 B | 1,057,772.12 ns / 1,584 B | 836,226.39 ns / 2,337.33 B |
| 同期ストリームを 16 件中 1 件で終了、5 段 | 131.58 ns / 0 B | 432.90 ns / 1,104 B | 940.58 ns / 3,496 B | 498.78 ns / 1,640 B | 380.46 ns / 1,104 B | 748.64 ns / 1,768 B |
| 非同期ストリームを 16 件中 1 件で終了、5 段 | 2,002.35 ns / <0.01 B | 2,912.28 ns / 1,583.02 B | 10,875.92 ns / 4,447.25 B | 7,889.57 ns / 2,118.24 B | 3,084.31 ns / 1,583.07 B | 3,852.83 ns / 2,325.25 B |
| 3 段中の最初で短絡、繰り返し | 2.31 ns / 0 B† | 6.73 ns / 0 B† | 119.77 ns / 552 B | 106.99 ns / 320 B | 35.95 ns / 0 B† | 172.57 ns / 288 B |
| 非同期フック成功、スコープ内の初回 | 868.61 ns / 792 B | 925.42 ns / 864 B | 1,801.52 ns / 1,616 B | 1,131.05 ns / 1,136 B | 1,051.38 ns / 920 B | 1,044.27 ns / 1,128 B |
| 非同期フック成功、繰り返し | 26.37 ns / 0 B† | 52.17 ns / 0 B† | 229.75 ns / 768 B | 163.26 ns / 320 B | 85.15 ns / 0 B† | 253.72 ns / 360 B |
| 非同期フックの最外段で失敗、初回 | 5,683.44 ns / 1,656 B | 10,879.90 ns / 4,168.30 B | 8,772.54 ns / 3,712.28 B | 7,822.47 ns / 3,544.21 B | 8,433.53 ns / 3,328 B | 12,165.82 ns / 5,208.32 B |

### .NET 10.0.16

| 測定項目 | Zendiator 2.2.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync、ミドルウェアなし | 1.40 ns / 0 B† | 9.01 ns / 0 B† | 41.04 ns / 200 B | 41.60 ns / 64 B | 30.00 ns / 0 B† | 31.33 ns / 0 B† |
| SendAsync、5 段 | 4.59 ns / 0 B† | 17.46 ns / 0 B† | 144.88 ns / 1,016 B | 93.15 ns / 544 B | 43.53 ns / 0 B† | 163.66 ns / 0 B† |
| 同一スコープで再取得して送信、0 段 | 28.18 ns / 0 B† | 40.22 ns / 0 B† | 64.95 ns / 200 B | 75.28 ns / 64 B | 57.26 ns / 0 B† | 73.30 ns / 0 B† |
| 同一スコープで再取得して送信、5 段 | 37.18 ns / 0 B† | 51.34 ns / 0 B† | 178.70 ns / 1,016 B | 128.71 ns / 544 B | 65.86 ns / 0 B† | 201.11 ns / 0 B† |
| スコープを作成し、1 回送信して破棄、5 段 | 79.94 ns / 344 B | 138.03 ns / 568 B | 232.30 ns / 1,400 B | 185.99 ns / 920 B | 619.62 ns / 1,712 B | 328.53 ns / 856 B |
| PublishAsync、16 件の購読処理が同期完了 | 150.63 ns / 0 B† | — | 1,007.71 ns / 4,784 B | 215.69 ns / 0 B† | 176.42 ns / 0 B† | 781.38 ns / 0 B† |
| 同期ストリームを 1,024 件列挙、5 段 | 27,222.64 ns / 0 B | 98,172.79 ns / 1,104 B | 197,288.32 ns / 3,592 B | 99,053.57 ns / 1,688 B | 100,834.31 ns / 1,104 B | 121,024.79 ns / 1,808 B |
| 非同期ストリームを 1,024 件列挙、5 段 | 187,034.96 ns / 0 B | 613,641.26 ns / 1,584 B | 1,082,049.64 ns / 4,552 B | 619,302.48 ns / 2,168 B | 614,634.40 ns / 1,584 B | 677,810.63 ns / 2,368 B |
| 同期ストリームを 16 件中 1 件で終了、5 段 | 130.12 ns / 0 B | 409.78 ns / 1,104 B | 934.90 ns / 3,592 B | 404.28 ns / 1,688 B | 412.20 ns / 1,104 B | 811.23 ns / 1,808 B |
| 非同期ストリームを 16 件中 1 件で終了、5 段 | 1,133.60 ns / <0.01 B | 2,523.60 ns / 1,582.67 B | 4,439.86 ns / 4,542.84 B | 2,112.80 ns / 2,166.52 B | 2,908.62 ns / 1,582.45 B | 4,148.59 ns / 2,365.42 B |
| 3 段中の最初で短絡、繰り返し | 3.05 ns / 0 B† | 6.98 ns / 0 B† | 100.52 ns / 584 B | 93.61 ns / 352 B | 31.21 ns / 0 B† | 119.05 ns / 312 B |
| 非同期フック成功、スコープ内の初回 | 703.10 ns / 792 B | 805.80 ns / 864 B | 1,679.59 ns / 1,648 B | 1,292.23 ns / 1,168 B | 934.82 ns / 920 B | 1,270.80 ns / 1,152 B |
| 非同期フック成功、繰り返し | 24.38 ns / 0 B† | 52.49 ns / 0 B† | 233.59 ns / 800 B | 140.55 ns / 352 B | 72.79 ns / 0 B† | 210.55 ns / 384 B |
| 非同期フックの最外段で失敗、初回 | 5,367.25 ns / 1,656 B | 10,256.14 ns / 4,168.28 B | 8,982.05 ns / 3,744.19 B | 8,336.52 ns / 3,576.30 B | 7,867.03 ns / 3,328 B | 11,785.24 ns / 5,232.27 B |

## 各項目で測定した処理

- **リクエスト**　DI コンテナーは測定前に構築します。`SendAsync` は取得済みのメディエーターを使い、同期的に完了します。5 段のケースでは同期の `Before` で 5 回入力を変換します。再取得の行では同じスコープからメディエーターを再び取得します。新規スコープの行ではスコープの作成、1 回の送信、破棄までを含めます。
- **通知**　`PublishAsync` が 16 件の購読処理を呼び、それぞれが同期的に完了します。
- **ストリーム**　1,024 件すべて、または 16 件中の先頭の 1 件を読み、列挙子を破棄するまでを測定します。非同期入力では要素ごとに `Task.Yield()` を実行します。Zendiator はイテレーターを再利用可能なカーソルに変換します。ほかのライブラリは各ライブラリの API とコンパイラが生成するイテレーターを使います。列挙側はすべて `ValueTask` のビルダーをプールします。生成したカーソルの結果は手書きの実装と照合します。
- **短絡**　3 段の先頭で結果を返し、ハンドラーが呼ばれないことを確認します。
- **非同期フック**　スコープ単位のフック 3 件とハンドラー 1 件が同期的に完了します。初回には作成済みのスコープから呼び出し先を取得する時間も含めます。初回の測定では 1 回の反復に 16,384 個のスコープを用意します。スコープの作成と破棄は測定区間の外です。失敗時は最外段の `Before` が例外を送出し、同じ段のエラー処理と終了処理が実行されます。ハンドラーは呼ばれません。

[フックの検証コード](HPeerComparison/HValidation.cs)で呼び出し順とインスタンスの同一性を確認できます。最外段の失敗時に生成されるインスタンス数は Zendiator が 1 個、MediatR と Foundatio が 3 個ずつ、ほかの 3 ライブラリは 4 個ずつです。[今回の DispatchR の登録方法](HPeerComparison/HAdapters.cs)では、別名での登録を介して最外段の同じインスタンスが測定区間の外で 2 回破棄されます。ほかのインスタンスは 1 回ずつ破棄されます。

メモリの測定にはワーカースレッドでの割り当ても含まれます。各プロセスの割り当て総量と操作数、時間と割り当て量の平均、同率の相手を[測定記録](../docs/benchmarks/2.2.0/comparison.json)に収録しました。

特に .NET 11 で 1,024 件を非同期に読み取るときは、Zendiator の平均時間がプロセスによって約 266 µs から 1.32 ms まで変動しました。6 回のうち 1 回で 227 操作に対して 2,328 B、残りの 5 回で 0 B を記録しました。6 回の B/操作を単純平均した値が表の 1.71 B です。

## 比較を再現する

Python 3.12 以降とタグ `v2.2.0` のクリーンな作業ツリーを使います。測定記録の `2af14e28343f52e3968f0e37ab999e265702e8c5` はリリース前の実装コミットです。リポジトリのルートから実行し、出力先には作業ツリーの外にある未使用のパスを指定してください。

| ランタイム | SDK | 測定回数 |
| --- | --- | ---: |
| .NET 11.0.1 | 11.0.100 | 498 |
| .NET 10.0.16 | 11.0.100 | 498 |

コマンドごとに `PATH` で対応する `dotnet` を選び、`dotnet --version` と `dotnet --list-runtimes` で確認します。実行計画だけを見る場合は `--dry-run` を付けてください。

```powershell
$driver = 'benchmarks/Zendiator.UseCaseBenchmarks/run_interleaved.py'
python $driver --paired --runtime 11.0.1 --expect-sdk 11.0.100 --affinity 0xF --output ../paired-11
python $driver --paired --runtime 10.0.16 --affinity 0xF --output ../paired-10
```

同じ性能のコアを使えるようにマスクを調整します。CPU を固定しない場合は `--affinity` を省略できます。ドライバーはプロセスの準備時と終了時に CPU の割り当てを確認します。SDK を変更する場合は `--expect-sdk` で指定します。ランタイムは指定したバージョンと一致する必要があります。

ドライバーはロックファイルに従って依存関係を復元し、比較用プロジェクトごとに BenchmarkDotNet の実行ファイルを 1 回ビルドします。動作を確認してから 83 通りの組み合わせを 6 回ずつ測定します。各プロセスでは 10 回のウォームアップ後に 12 回測定します。反復時間の設定は 125 ms です。初回フックの測定では呼び出し回数を固定します。

出力先に `paired.json`、実行順、プロセスの識別情報、バイナリのハッシュ、検証記録、ログが残ります。中断後は同じ引数に `--resume` を加えて再開します。項目ごとにビルドする場合は `--paired` と `--affinity` を両方外します。この方法では論理 CPU を 1 個に固定し、20 回のウォームアップ後に 12 回測定します。反復時間の設定は 500 ms です。逆順で測定する場合は別の出力先を指定し、`--reverse` を加えます。

## 実際に処理が中断する場合の時間と割り当て量を測る

[V2 の測定プログラム](Zendiator.V2Benchmarks/Program.cs)は .NET 10 と .NET 11 で動作します。`--allocations` を付けると、中断した処理を同じスレッドで再開して結果の合計値を検査します。引数なしで実行すると、スレッドプールを使って測定し、結果を CSV に出力します。151 ルートの構成、入力検証と応答の Union、リスナーがないときの計測負荷も対象です。

各ケースで同じ処理を 1 万回実行してから、同じループを使って次の 1 万回を測定します。どちらの合計値も期待値と照合します。本計測中に実行スレッドで 1 B でも割り当てが発生すると検査は失敗します。

```powershell
$project = 'benchmarks/Zendiator.V2Benchmarks'
dotnet build $project -c Release
foreach ($framework in 'net10.0', 'net11.0') {
    dotnet "$project/bin/Release/$framework/Zendiator.V2Benchmarks.dll" --allocations
    dotnet "$project/bin/Release/$framework/Zendiator.V2Benchmarks.dll"
}
```

[割り当て量の検査](Zendiator.V2Benchmarks/AllocationChecks.cs) · [2.0.0 の検査結果](../docs/benchmarks/2.0.0/allocations.csv) · [2.0.0 の処理時間の測定値](../docs/benchmarks/2.0.0/probes.csv)

## Union の呼び出しを比較する

[Union の比較](UnionComparison/UnionBenchmarks.cs)は上記の 14 項目とは別に実行します。.NET 11 SDK とランタイム 11.0.0 を用意し、`benchmarks/UnionComparison` ディレクトリから実行してください。

```powershell
dotnet run -c Release -- --filter '*' --artifacts ../../../zendiator-union --exporters json
```

既定ではプロジェクト参照を使います。パッケージを測定する場合は `ZENDIATOR_BENCH_PACKAGE_VERSION` にバージョンを指定し、`ZENDIATOR_BENCH_PACKAGE_FEED` に NuGet ディレクトリか HTTPS の v3 サービスインデックスを指定します。ビルド時にフィードからパッケージを取得し、復元したアーカイブと SHA-256 が一致することを確認します。

## 過去の測定結果

[2.0.0](../docs/benchmarks/2.0.0/report.md) · [1.1.0](../docs/benchmarks/1.1.0/comparison.json) · [1.0.1](results/f2973af-representative-summary.csv) · [1.0.0 の対照測定](results/8140637-allocation-baseline.csv) · [1.0.0 のリリース前](results/0d53c53-representative-summary.csv)
