# .NET 10 と .NET 11 向けの C# メディエーター Zendiator 2.2

[English](README.md) · [Documentation index](llms.txt) · [NuGet](https://www.nuget.org/packages/Zendiator) · [更新手順](docs/upgrading.ja.md) · [MediatR からの移行](docs/migrating-from-mediatr.ja.md) · [リリースノート](docs/release/2.2.0-release-notes.ja.md)

Zendiator は、CQRS のリクエスト、通知、ストリームを処理する型付きの C# コードを生成します。`SendAsync` にカーソルを合わせると、ミドルウェアの実行順と後続の配信先が分かり、リンクからハンドラーへ移動できます。.NET 10 と 11、Native AOT に対応しています。

- **ビルド時に見落としを検出します。** 短絡応答のケース漏れは `ZEN2010`、並列購読者が `DbContext` などのスコープ付き依存を共有する場合は警告 `ZEN2015`、シングルトンがスコープ付き依存を保持する場合はエラー `ZEN2016` で知らせます。
- **HTTP から後続配信まで追えます。** [実行計画](docs/diagnostics/configuration.ja.md)にはルート、応答コード、[Cascaded の配信先](docs/pipelines.ja.md)が並びます。トランザクション内で Outbox に書き込み、外側のミドルウェアが正常に戻った後で通知できます。
- **ストリームの変換をまとめて実行します。** [プールしたカーソル](docs/streaming.ja.md)が対応する変換処理を融合します。[Pub/Sub](docs/pubsub.ja.md) はキー別の購読、スコープ終了時の自動解除、[SSE](docs/aspnetcore.ja.md) に対応します。割り当てが 0 B になる条件は後半の測定表にまとめました。

## インストール

NuGet がプロジェクトに合わせて `net10.0` または `net11.0` のライブラリを選びます。C# 14 以降を使ってください。.NET 11 で試す場合は下の例で `-f net11.0` を指定します。.NET 11 SDK では C# 15 の `union` も使えます。メディエーターを登録するプロジェクトに `Zendiator` を追加します。コンソールアプリには DI コンテナーも追加してください。

チェックアウトしたソースを試すには、[ホストや注文 API の実行手順](samples/README.md#build-from-the-checkout)を参照してください。

```sh
dotnet new console -n FirstRequest -f net10.0
cd FirstRequest
dotnet add package Zendiator --version 2.2.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

## SendAsync でリクエストを送る

`Program.cs` を次のコードに置き換えて `dotnet run` を実行すると、`42` と表示されます。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator();
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
Console.WriteLine(await mediator.SendAsync(new Add(20, 22)));

public readonly record struct Add(int Left, int Right) : IRequest<int>
{
    [Handler]
    public static ValueTask<int> HandleAsync(Add request, CancellationToken token)
        => new(request.Left + request.Right);
}
```

`AddZendiator()` は呼び出し元のアセンブリからハンドラーを探します。処理を別のクラスに書く場合は `IRequestHandler<TRequest, TResponse>` を実装してクラスに `[Handler]` を付けます。[入門ガイド](docs/getting-started.ja.md)ではミドルウェアで入力の前後の空白を取り除いてからハンドラーに渡します。

上の例で `SendAsync` にカーソルを合わせると、`Add.HandleAsync` へのリンクが表示されます。明示的インターフェイス実装の場合は、実装クラスとインターフェイスのメソッドの両方にリンクします。プロジェクトに `<ZendiatorEmitExecutionPlan>true</ZendiatorEmitExecutionPlan>` を指定すると、`obj/ZendiatorPlan.md` に実行計画が出力されます。

## Pub/Sub でジョブの進捗を受け取る

エクスポートの開始後に進捗画面を開いたとします。ジョブのキーを指定して購読すると、現在の進捗がすぐに届き、その後の更新も受け取れます。

上のコンソールプロジェクトにパッケージを追加し、`Program.cs` を次の内容に置き換えます。Pub/Sub は `AddZendiator` を呼ばずに単独でも使えます。

```sh
dotnet add package Zendiator.PubSub --version 2.2.0
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.PubSub;

var services = new ServiceCollection();
services.AddZendiatorPubSub(o => o.AddKeyedTopic<string, int>(replayLatest: true));
using var provider = services.BuildServiceProvider(validateScopes: true);
using var scope = provider.CreateScope();
var publisher = scope.ServiceProvider.GetRequiredService<IPublisher<string, int>>();
var subscriber = scope.ServiceProvider.GetRequiredService<ISubscriber<string, int>>();

await publisher.PublishAsync("export", 25);
using var subscription = subscriber.Subscribe(
    "export", percent => Console.WriteLine($"{percent}%"), replayLatest: true);
await publisher.PublishAsync("import", 50);
await publisher.PublishAsync("export", 75);
```

`dotnet run` を実行すると、購読開始時に `25%`、次の更新で `75%` が表示されます。`import` は別のキーなので、この購読者には届きません。購読ハンドルを破棄すると配信が止まります。

ブラウザーに進捗を送る場合は [`StreamAsync` と SSE](docs/pubsub.ja.md#sse-でブラウザーに配信する) を組み合わせます。[`UsePubSub()`](docs/pubsub.ja.md#静的な通知を転送する) を使えば、メディエーターの通知も転送できます。トピックは同じプロセス内で動作し、既定では DI スコープごとに分かれます。

## 用途に合う API を選ぶ

| 用途 | Zendiator 2.2 の API |
| --- | --- |
| クエリやコマンドを 1 つのハンドラーに送る | [`SendAsync`、同期の `Send`](docs/dispatch.ja.md) |
| 複数のハンドラーから順に結果を集める | [`SendAllAsync`、`SendAll`](docs/dispatch.ja.md#複数のハンドラーを順に呼ぶ) |
| 登録したハンドラーにイベントを通知する | [`PublishAsync`、同期の `Publish`](docs/pipelines.ja.md#イベントを通知する) |
| 実行中に型やキーを指定して購読する | [`Zendiator.PubSub`](docs/pubsub.ja.md) |
| トランザクションの前後でイベントを連鎖させる | [`Cascaded` と `IOutboxSink`](docs/pipelines.ja.md) |
| 非同期ストリームを読み取る、途中で止める | [`StreamAsync` と `await foreach`](docs/streaming.ja.md) |
| 入力検証、計測、再試行、キャッシュを追加する | [`[Middleware]` のコールバックと `IMiddleware<TRequest, TResponse>`](docs/pipelines.ja.md) |
| 登録したリクエストを 1 つの型で送る | [`GenerateRequestUnion("OrderCommand")`](docs/unions.ja.md) |
| 成功と入力エラーを型で区別して返す | [C# 15 の応答 Union と `UnionOutcome<T>`](docs/unions.ja.md) |
| デシリアライズしたリクエストを登録済みの型に限って送る | [`TrySendAsync`、`SendObjectAsync`](docs/aspnetcore.ja.md#outbox-のメッセージを再送する) |

モジュールごとに構成を分けるには `AddZendiator<TModule>()` を使います。どちらの登録方法でも、[ハンドラーの選択と DI の設定](docs/dispatch.ja.md)は共通です。[サンプル一覧](samples/README.md)から各 API を試せます。

## 適用範囲と対象外の機能

ハンドラーを 1 つ呼ぶだけなら、直接呼び出せます。ミドルウェアの順序、複数の購読者への配信、ストリーム、Outbox や HTTP 応答の扱いを複数の呼び出し元でそろえたい場合に Zendiator が役立ちます。

生成器はビルド時の登録を読み取ります。後から読み込むハンドラーの動的探索や、任意の DI ファクトリーのスレッド安全性の判定は行いません。Pub/Sub の配信はプロセス内に限られます。トランザクション管理、Outbox の永続化、再送はアプリケーションが担当します。

## NuGet パッケージ

| パッケージ | 追加するプロジェクト |
| --- | --- |
| [Zendiator](src/Zendiator/README.md) | `AddZendiator` を呼ぶアプリやモジュール。ランタイム、ジェネレーター、診断機能を含みます。 |
| [Zendiator.Abstractions](src/Zendiator.Abstractions/README.md) | メッセージを定義したりハンドラーを実装したりする共有ライブラリ |
| [Zendiator.PubSub](src/Zendiator.PubSub/README.md) | 型別・キー別の購読、最新値の再配信、容量制限付きストリームを使うアプリ |
| [Zendiator.AspNetCore](src/Zendiator.AspNetCore/README.md) | HTTP エンドポイント、OpenAPI、SSE を使う ASP.NET Core アプリ |
| [Zendiator.Testing](src/Zendiator.Testing/README.md) | ミドルウェアを含めてハンドラーをテストし、内部の呼び出しだけを差し替えるテストプロジェクト |
| [Zendiator.CodeFixes](src/Zendiator.CodeFixes/README.md) | ハンドラーの追加や MediatR・1.x からの移行に Roslyn のコード修正を使うプロジェクト |

### 必要な連携だけを追加する

リクエストの検証には [ZenValidation.Zendiator](https://www.nuget.org/packages/ZenValidation.Zendiator)、トピックの検証には [ZenValidation.Zendiator.PubSub](https://www.nuget.org/packages/ZenValidation.Zendiator.PubSub)、応答やストリームの変換には [ZenMapper.Zendiator](https://www.nuget.org/packages/ZenMapper.Zendiator) を使えます。

## ASP.NET Core Minimal API と Native AOT

[注文 API](samples/Zendiator.Sample.Api/Program.cs) は `[MapPost("/api/orders")]` を付けたリクエストを `app.MapZendiatorEndpoints()` で公開します。数量が 1 未満の場合は、注文番号を発行する前にミドルウェアが処理を止めます。応答の Union に合わせて 201、400、403 のいずれかを返します。入力エラーの型が Union に含まれていないと、ビルド時に `ZEN2010` が出ます。

[連携ガイド](docs/aspnetcore.ja.md)では System.Text.Json で保存した Outbox のメッセージを再送し、OpenTelemetry でトレースやメトリクスを収集します。発行前に [Native AOT の要件](docs/release/known-limitations.md#native-aot)を確認してください。

## .NET メディエーターの性能比較

### 2.2.0 の呼び出しと割り当て

直接呼び出しと `SendAsync` は同じ応答 Union を返します。成功ケースの値型を格納するため、どちらも 24 B を割り当てます。ストリームは同期完了する 1,024 件の各値に 1 を加える処理を 5 回重ね、全件の合計を照合しました。Pub/Sub の測定に HTTP 通信や SSE は含みません。

Windows x64、Intel Core Ultra 7 258V、Release で、2.1.0 と 2.2.0 候補を 12 ペア、ペアごとに起動順を入れ替えて実行しました。各セルはウォームアップを除いた 1 操作当たりの中央値と四分位範囲です。別の処理も動作するホストで論理 CPU 0〜3 に固定しました。

#### .NET 10.0.16

| 操作 | 中央値 | 四分位範囲 | 割り当て |
| --- | ---: | ---: | ---: |
| 応答 Union、ハンドラーを直接呼び出し | 2.79 ns | 2.59–2.91 ns | 24 B |
| 同じ応答を SendAsync 経由で取得 | 30.43 ns | 28.82–31.72 ns | 24 B |
| 登録から生成したリクエスト Union の作成と送信 | 1.25 ns | 1.20–1.28 ns | 0 B |
| InlineUnion の作成と送信 | 1.24 ns | 1.20–1.28 ns | 0 B |
| 手書きの非同期イテレーター 5 段、1,024 件 | 101,415.11 ns | 99,145.21–103,506.93 ns | 936 B |
| StreamAsync で変換 5 段を融合、1,024 件 | 5,513.36 ns | 5,114.72–5,804.55 ns | 0 B |
| 同期完了する購読者 16 人に配信 | 23.74 ns | 23.55–25.44 ns | 0 B |
| 文字列キーで購読者 4 人に配信 | 10.73 ns | 10.18–11.02 ns | 0 B |
| 購読、配信、購読解除 | 38.58 ns | 37.64–40.22 ns | 0 B |

#### .NET 11.0.1

| 操作 | 中央値 | 四分位範囲 | 割り当て |
| --- | ---: | ---: | ---: |
| 応答 Union、ハンドラーを直接呼び出し | 2.71 ns | 2.58–3.00 ns | 24 B |
| 同じ応答を SendAsync 経由で取得 | 30.34 ns | 29.78–31.85 ns | 24 B |
| 登録から生成したリクエスト Union の作成と送信 | 1.28 ns | 1.19–1.33 ns | 0 B |
| InlineUnion の作成と送信 | 1.26 ns | 1.20–1.33 ns | 0 B |
| 手書きの非同期イテレーター 5 段、1,024 件 | 98,590.60 ns | 93,738.57–102,150.07 ns | 936 B |
| StreamAsync で変換 5 段を融合、1,024 件 | 5,323.52 ns | 5,149.21–5,605.69 ns | 0 B |
| 同期完了する購読者 16 人に配信 | 23.73 ns | 22.90–26.07 ns | 0 B |
| 文字列キーで購読者 4 人に配信 | 9.89 ns | 9.73–10.24 ns | 0 B |
| 購読、配信、購読解除 | 39.44 ns | 38.53–42.93 ns | 0 B |

[ストリームと Pub/Sub の処理](benchmarks/Zendiator.V21Benchmarks/) · [応答 Union のハンドラー](benchmarks/UnionComparison/Messages.cs) · [測定コードと各回の結果](docs/benchmarks/2.2.0/direct.md)

### 6 ライブラリの比較（2.2.0）

BenchmarkDotNet でライブラリの実行順を交互に入れ替え、各項目を別プロセスで 6 回ずつ測定しました。各セルは 1 操作当たりの平均時間と割り当て量です。† は丸める前の最小割り当てが同率の項目、— は未対応の項目です。

#### .NET 10.0.16 · Zendiator 2.2.0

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

#### .NET 11.0.1 · Zendiator 2.2.0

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

[.NET 10 と .NET 11 の比較と測定条件](benchmarks/README.ja.md) · [丸める前の測定値](docs/benchmarks/2.2.0/comparison.json) · [変更履歴](CHANGELOG.md) · [問題の報告](https://github.com/Htkym/zendiator/issues) · [MIT ライセンス](LICENSE)
