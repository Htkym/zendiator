# Zendiator のベンチマーク

[English](README.md) · [.NET 10 の結果](../docs/benchmarks/2.1.0/report-net10.ja.md) · [測定値](../docs/benchmarks/2.1.0/measurements-net10.json) · [.NET 11 の結果](../docs/benchmarks/2.1.0/report.ja.md) · [測定値](../docs/benchmarks/2.1.0/measurements.json)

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

## Zendiator 2.1.0 と他の .NET メディエーターの性能比較

[English](README.md) · [2.1.0 の目標と実測値](../docs/benchmarks/2.1.0/report.ja.md) · [各回の測定値とビルドのハッシュ](../docs/benchmarks/2.1.0/comparison.json) · [測定項目の定義](representative.json)

Zendiator 2.1.0 は .NET 11 と .NET 10 のいずれも 14 項目すべてで平均処理時間が最短でした。割り当て量も全項目で最小で、そのうち .NET 11 では 7 項目、.NET 10 では 7 項目が同率でした。結果は今回の実装、負荷、測定環境に限られます。小さな差は測定ごとのばらつきに含まれる場合があります。

## 項目別の測定結果

各セルは 1 操作あたりの平均時間とマネージドメモリの割り当て量です。0 より大きく 0.01 B/op に満たない値は `<0.01 B` と表示しました。横線は Immediate.Handlers に対応する通知処理がないことを示します。† は丸める前の割り当て量が同率最小だったライブラリです。

Windows 11 x64、Intel Core Ultra 7 258V、BenchmarkDotNet 0.15.8、Release ビルド、既定の JIT、ワークステーション GC で測定しました。この端末の高性能コア 4 個にあたる論理 CPU 0 ～ 3 を全ライブラリに割り当てました。ライブラリの実行順を交互に入れ替え、各項目を別プロセスで 6 回ずつ測定しました。

### .NET 11.0.1

| 測定項目 | Zendiator 2.1.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync、ミドルウェアなし | 1.93 ns / 0 B† | 13.63 ns / 0 B† | 60.85 ns / 192 B | 60.62 ns / 56 B | 48.78 ns / 0 B† | 49.51 ns / 0 B† |
| SendAsync、5 段 | 4.64 ns / 0 B† | 26.51 ns / 0 B† | 214.77 ns / 968 B | 128.49 ns / 496 B | 67.29 ns / 0 B† | 244.53 ns / 0 B† |
| 同一スコープで再取得して送信、0 段 | 41.77 ns / 0 B† | 61.41 ns / 0 B† | 93.11 ns / 192 B | 112.56 ns / 56 B | 91.92 ns / 0 B† | 91.89 ns / 0 B† |
| 同一スコープで再取得して送信、5 段 | 48.07 ns / 0 B† | 70.26 ns / 0 B† | 263.32 ns / 968 B | 171.05 ns / 496 B | 99.87 ns / 0 B† | 312.26 ns / 0 B† |
| スコープを作成し、1 回送信して破棄、5 段 | 111.97 ns / 344 B | 181.20 ns / 568 B | 366.10 ns / 1,352 B | 274.89 ns / 872 B | 869.36 ns / 1,712 B | 600.41 ns / 856 B |
| PublishAsync、16 件の購読処理が同期完了 | 231.81 ns / 0 B† | — | 1,315.27 ns / 4,392 B | 354.02 ns / <0.01 B | 300.03 ns / 0 B† | 1,003.17 ns / 0 B† |
| 同期ストリームを 1,024 件列挙、5 段 | 36,675.96 ns / 0 B | 136,983.60 ns / 1,104 B | 265,611.37 ns / 3,496 B | 129,930.09 ns / 1,640 B | 136,294.90 ns / 1,104 B | 149,375.86 ns / 1,777.33 B |
| 非同期ストリームを 1,024 件列挙、5 段 | 208,244.58 ns / 0.02 B | 631,870.41 ns / 1,584 B | 1,020,288.95 ns / 4,456 B | 592,047.73 ns / 2,120 B | 706,405.41 ns / 1,584 B | 790,063.22 ns / 2,356 B |
| 同期ストリームを 16 件中 1 件で終了、5 段 | 137.89 ns / 0 B | 410.96 ns / 1,104 B | 1,003.14 ns / 3,496 B | 480.50 ns / 1,640 B | 426.94 ns / 1,104 B | 798.77 ns / 1,768 B |
| 非同期ストリームを 16 件中 1 件で終了、5 段 | 8,464.61 ns / <0.01 B | 28,959.63 ns / 1,583.33 B | 49,486.77 ns / 4,453.13 B | 37,571.51 ns / 2,119.38 B | 20,342.73 ns / 1,583.46 B | 48,978.72 ns / 2,327.04 B |
| 3 段中の最初で短絡、繰り返し | 3.06 ns / 0 B† | 7.58 ns / 0 B† | 145.05 ns / 552 B | 129.29 ns / 320 B | 53.56 ns / 0 B† | 156.31 ns / 288 B |
| 非同期フック成功、スコープ内の初回 | 1,015.59 ns / 792 B | 1,050.29 ns / 864.00 B | 3,579.97 ns / 1,616 B | 1,561.24 ns / 1,136 B | 1,294.58 ns / 920 B | 1,094.23 ns / 1,128 B |
| 非同期フック成功、繰り返し | 35.40 ns / 0 B† | 67.92 ns / 0 B† | 275.93 ns / 768 B | 170.07 ns / 320 B | 101.87 ns / 0 B† | 282.85 ns / 360 B |
| 非同期フックの最外段で失敗、初回 | 6,410.83 ns / 1,656 B | 12,983.91 ns / 4,168.29 B | 10,251.57 ns / 3,712.10 B | 9,231.90 ns / 3,544.12 B | 9,092.22 ns / 3,328 B | 14,415.93 ns / 5,208.18 B |

### .NET 10.0.16

| 測定項目 | Zendiator 2.1.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync、ミドルウェアなし | 1.71 ns / 0 B† | 11.88 ns / 0 B† | 71.66 ns / 200 B | 68.86 ns / 64 B | 42.11 ns / 0 B† | 48.37 ns / 0 B† |
| SendAsync、5 段 | 4.95 ns / 0 B† | 21.35 ns / 0 B† | 184.96 ns / 1,016 B | 116.68 ns / 544 B | 45.95 ns / 0 B† | 183.76 ns / 0 B† |
| 同一スコープで再取得して送信、0 段 | 32.76 ns / 0 B† | 46.30 ns / 0 B† | 72.44 ns / 200 B | 88.26 ns / 64 B | 62.32 ns / 0 B† | 75.76 ns / 0 B† |
| 同一スコープで再取得して送信、5 段 | 48.61 ns / 0 B† | 57.12 ns / 0 B† | 205.54 ns / 1,016 B | 154.89 ns / 544 B | 73.28 ns / 0 B† | 227.57 ns / 0 B† |
| スコープを作成し、1 回送信して破棄、5 段 | 93.16 ns / 344 B | 181.46 ns / 568 B | 285.55 ns / 1,400 B | 216.77 ns / 920 B | 759.84 ns / 1,712 B | 398.94 ns / 856 B |
| PublishAsync、16 件の購読処理が同期完了 | 170.82 ns / 0 B† | — | 1,179.87 ns / 4,784 B | 231.37 ns / 0 B† | 202.08 ns / 0 B† | 840.36 ns / 0 B† |
| 同期ストリームを 1,024 件列挙、5 段 | 28,611.46 ns / 0 B | 104,942.36 ns / 1,104 B | 216,032.78 ns / 3,592 B | 107,587.29 ns / 1,688 B | 111,343.47 ns / 1,104 B | 126,000.19 ns / 1,808 B |
| 非同期ストリームを 1,024 件列挙、5 段 | 133,491.98 ns / 0 B | 440,144.67 ns / 1,584 B | 749,861.20 ns / 4,552 B | 452,884.33 ns / 2,168 B | 432,410.15 ns / 1,584 B | 531,540.61 ns / 2,378.67 B |
| 同期ストリームを 16 件中 1 件で終了、5 段 | 121.48 ns / 0 B | 335.05 ns / 1,104 B | 920.79 ns / 3,592 B | 458.27 ns / 1,688 B | 367.75 ns / 1,104 B | 735.21 ns / 1,808 B |
| 非同期ストリームを 16 件中 1 件で終了、5 段 | 2,054.85 ns / <0.01 B | 3,713.16 ns / 1,582.42 B | 5,589.46 ns / 4,542.84 B | 3,395.05 ns / 2,161.74 B | 3,332.35 ns / 1,581.49 B | 4,226.12 ns / 2,364.18 B |
| 3 段中の最初で短絡、繰り返し | 2.38 ns / 0 B† | 6.25 ns / 0 B† | 112.35 ns / 584 B | 102.52 ns / 352 B | 35.69 ns / 0 B† | 130.24 ns / 312 B |
| 非同期フック成功、スコープ内の初回 | 819.03 ns / 792 B | 912.11 ns / 864 B | 1,761.98 ns / 1,648 B | 1,512.16 ns / 1,168 B | 1,144.58 ns / 920 B | 1,453.93 ns / 1,152 B |
| 非同期フック成功、繰り返し | 30.54 ns / 0 B† | 59.11 ns / 0 B† | 218.14 ns / 800 B | 159.99 ns / 352 B | 79.36 ns / 0 B† | 237.55 ns / 384 B |
| 非同期フックの最外段で失敗、初回 | 6,195.65 ns / 1,656 B | 11,355.01 ns / 4,168.11 B | 8,844.72 ns / 3,744.16 B | 8,695.43 ns / 3,576.16 B | 8,601.24 ns / 3,328 B | 13,098.97 ns / 5,232.22 B |

## 各項目で測定した処理

- **リクエスト**　DI コンテナーは測定前に構築します。`SendAsync` は取得済みのメディエーターを使い、同期的に完了します。5 段のケースでは同期の `Before` で 5 回入力を変換します。再取得の行では同じスコープからメディエーターを再び取得します。新規スコープの行ではスコープの作成、1 回の送信、破棄までを含めます。
- **通知**　`PublishAsync` が 16 件の購読処理を呼び、それぞれが同期的に完了します。
- **ストリーム**　1,024 件すべて、または 16 件中の先頭の 1 件を読み、列挙子を破棄するまでを測定します。非同期入力では要素ごとに `Task.Yield()` を実行します。Zendiator はイテレーターを再利用可能なカーソルに変換します。ほかのライブラリは各ライブラリの API とコンパイラが生成するイテレーターを使います。列挙側はすべて `ValueTask` のビルダーをプールします。生成したカーソルの結果は手書きの実装と照合します。
- **短絡**　3 段の先頭で結果を返し、ハンドラーが呼ばれないことを確認します。
- **非同期フック**　スコープ単位のフック 3 件とハンドラー 1 件が同期的に完了します。初回には作成済みのスコープから呼び出し先を取得する時間も含めます。初回の測定では 1 回の反復に 16,384 個のスコープを用意します。スコープの作成と破棄は測定区間の外です。失敗時は最外段の `Before` が例外を送出し、同じ段のエラー処理と終了処理が実行されます。ハンドラーは呼ばれません。

[フックの検証コード](HPeerComparison/HValidation.cs)で呼び出し順とインスタンスの同一性を確認できます。最外段の失敗時に生成されるインスタンス数は Zendiator が 1 個、MediatR と Foundatio が 3 個ずつ、ほかの 3 ライブラリは 4 個ずつです。[今回の DispatchR の登録方法](HPeerComparison/HAdapters.cs)では、別名での登録を介して最外段の同じインスタンスが測定区間の外で 2 回破棄されます。ほかのインスタンスは 1 回ずつ破棄されます。

メモリの測定にはワーカースレッドでの割り当ても含まれます。各プロセスの割り当て総量と操作数、時間と割り当て量の平均、同率の相手を[測定記録](../docs/benchmarks/2.1.0/comparison.json)に収録しました。

## 比較を再現する

Python 3.12 以降と、測定したコミット `a2d896c20c1e2538ce0c8bbd7c34f87ec0ef3d00` のクリーンな作業ツリーを使います。リポジトリのルートから実行し、出力先には作業ツリーの外にある未使用のパスを指定してください。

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

[割り当て量の検査](Zendiator.V2Benchmarks/AllocationChecks.cs) · [2.0.0 の検査結果](../docs/benchmarks/2.0.0/allocations.csv) · [2.0.0 の処理時間の測定値](../docs/benchmarks/2.0.0/probes.csv)

## Union の呼び出しを比較する

[Union の比較](UnionComparison/UnionBenchmarks.cs)は上記の 14 項目とは別に実行します。.NET 11 SDK とランタイム 11.0.0 を用意し、`benchmarks/UnionComparison` ディレクトリから実行してください。

```powershell
dotnet run -c Release -- --filter '*' --artifacts ../../../zendiator-union --exporters json
```

既定ではプロジェクト参照を使います。パッケージを測定する場合は `ZENDIATOR_BENCH_PACKAGE_VERSION` にバージョンを指定し、`ZENDIATOR_BENCH_PACKAGE_FEED` に NuGet ディレクトリか HTTPS の v3 サービスインデックスを指定します。ビルド時にフィードからパッケージを取得し、復元したアーカイブと SHA-256 が一致することを確認します。

## 過去の測定結果

[2.0.0](../docs/benchmarks/2.0.0/report.md) · [1.1.0](../docs/benchmarks/1.1.0/comparison.json) · [1.0.1](results/f2973af-representative-summary.csv) · [1.0.0 の対照測定](results/8140637-allocation-baseline.csv) · [1.0.0 のリリース前](results/0d53c53-representative-summary.csv)
