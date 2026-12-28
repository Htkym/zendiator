# .NET 10 と .NET 11 向けの C# メディエーター Zendiator 2.1

[English](README.md) · [NuGet](https://www.nuget.org/packages/Zendiator) · [2.0・1.x からの更新](docs/upgrading.ja.md) · [MediatR からの移行](docs/migrating-from-mediatr.ja.md) · [リリースノート](docs/release/2.1.0-release-notes.ja.md)

Zendiator は CQRS のコマンドやクエリ、通知、非同期ストリームを同じプロセス内で処理するメディエーターです。Native AOT に対応しており、MediatR の代替として MIT ライセンスで利用できます。

Roslyn のソースジェネレーターがビルド時に `AddZendiator` の登録を読み取り、ハンドラーごとに `IZendiator` のメソッドを生成します。ジェネリックなミドルウェアの型引数もルートごとに決まります。アプリを起動する前に[実行計画](docs/diagnostics/configuration.ja.md#実行計画)で呼び出し順を確認できます。

[**Zendiator.PubSub**](#pubsub-でジョブの進捗を受け取る) では、キーを指定してジョブを購読し、最新の進捗とその後の更新をブラウザーに届けられます。購読者 16 人が同期的に処理を完了する場合、1 回の配信での割り当ては [.NET 10 と 11 の実測](benchmarks/README.ja.md) でともに **0 B** でした。

## インストール

NuGet がプロジェクトに合わせて `net10.0` または `net11.0` のライブラリを選びます。C# 14 以降を使ってください。.NET 11 で試す場合は下の例で `-f net11.0` を指定します。.NET 11 SDK では C# 15 の `union` も使えます。メディエーターを登録するプロジェクトに `Zendiator` を追加します。コンソールアプリには DI コンテナーも追加してください。

チェックアウトしたソースを試すには、[ホストや注文 API の実行手順](samples/README.md#build-from-the-checkout)を参照してください。

```sh
dotnet new console -n FirstRequest -f net10.0
cd FirstRequest
dotnet add package Zendiator --version 2.1.0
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

## Pub/Sub でジョブの進捗を受け取る

エクスポートの開始後に進捗画面を開いたとします。ジョブのキーを指定して購読すると、現在の進捗がすぐに届き、その後の更新も受け取れます。

上のコンソールプロジェクトにパッケージを追加し、`Program.cs` を次の内容に置き換えます。Pub/Sub は `AddZendiator` を呼ばずに単独でも使えます。

```sh
dotnet add package Zendiator.PubSub --version 2.1.0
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

| 用途 | Zendiator 2.1 の API |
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

## NuGet パッケージ

| パッケージ | 追加するプロジェクト |
| --- | --- |
| [Zendiator](src/Zendiator/README.md) | `AddZendiator` を呼ぶアプリやモジュール。ランタイム、ジェネレーター、診断機能を含みます。 |
| [Zendiator.Abstractions](src/Zendiator.Abstractions/README.md) | メッセージを定義したりハンドラーを実装したりする共有ライブラリ |
| [Zendiator.PubSub](src/Zendiator.PubSub/README.md) | 型別・キー別の購読、最新値の再配信、容量制限付きストリームを使うアプリ |
| [Zendiator.AspNetCore](src/Zendiator.AspNetCore/README.md) | HTTP エンドポイント、OpenAPI、SSE を使う ASP.NET Core アプリ |
| [Zendiator.Testing](src/Zendiator.Testing/README.md) | ミドルウェアを含めてハンドラーをテストし、内部の呼び出しだけを差し替えるテストプロジェクト |
| [Zendiator.CodeFixes](src/Zendiator.CodeFixes/README.md) | ハンドラーの追加や MediatR・1.x からの移行に Roslyn のコード修正を使うプロジェクト |

## ASP.NET Core Minimal API と Native AOT

[注文 API](samples/Zendiator.Sample.Api/Program.cs) は `[MapPost("/api/orders")]` を付けたリクエストを `app.MapZendiatorEndpoints()` で公開します。数量が 1 未満の場合は、注文番号を発行する前にミドルウェアが処理を止めます。応答の Union に合わせて 201、400、403 のいずれかを返します。入力エラーの型が Union に含まれていないと、ビルド時に `ZEN2010` が出ます。

[連携ガイド](docs/aspnetcore.ja.md)では System.Text.Json で保存した Outbox のメッセージを再送し、OpenTelemetry でトレースやメトリクスを収集します。発行前に [Native AOT の要件](docs/release/known-limitations.md#native-aot)を確認してください。

## .NET メディエーターの性能比較

### Pub/Sub

| プロセス内の Pub/Sub 操作 | .NET 10.0.16 | .NET 11.0.0 |
| --- | ---: | ---: |
| 同期完了する非同期の購読者 16 人に配信 | 23.53 ns / 0 B | 22.05 ns / 0 B |
| 文字列キーで購読者 4 人に配信 | 9.91 ns / 0 B | 9.58 ns / 0 B |
| 1 人分の購読、配信、解除 | 38.47 ns / 0 B | 38.72 ns / 0 B |

表はウォームアップ後の 1 操作当たりの時間と割り当て量の中央値です。コンソール出力、HTTP 通信、SSE は含みません。8 回分の測定値と条件は [.NET 10](docs/benchmarks/2.1.0/report-net10.ja.md) と [.NET 11](docs/benchmarks/2.1.0/report.ja.md) のレポートにまとめました。

### メディエーターの呼び出し

[全項目の測定結果と再現手順](benchmarks/README.ja.md)

この環境では、Zendiator 2.1.0 は [.NET 10.0.16](benchmarks/README.ja.md#net-10016) と .NET 11.0.1 の両方で全 14 項目の平均処理時間が最短、割り当て量が最小でした。割り当て量が同率最小だったのは .NET 10 で 7 項目、.NET 11 で 7 項目です。最初の 2 行は同期的に完了する `SendAsync` です。 Union の生成と送信は [.NET 10](docs/benchmarks/2.1.0/report-net10.ja.md) と [.NET 11](docs/benchmarks/2.1.0/report.ja.md) で別に測定しました。

各セルは 1 操作あたりの平均時間とマネージドメモリの割り当て量です。Windows 11 x64、Intel Core Ultra 7 258V の高性能コア 4 個、.NET 11.0.1、Release ビルド、BenchmarkDotNet 0.15.8 で測定しました。ライブラリの実行順を交互に入れ替え、各項目を別プロセスで 6 回ずつ測定しました。横線は対応する機能がない項目です。† は丸める前の割り当て量が同率最小だったライブラリです。

| 測定項目 | Zendiator 2.1.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync、ミドルウェアなし | 1.36 ns / 0 B† | 10.36 ns / 0 B† | 44.99 ns / 192 B | 54.62 ns / 56 B | 37.97 ns / 0 B† | 35.62 ns / 0 B† |
| SendAsync、5 段 | 5.69 ns / 0 B† | 19.63 ns / 0 B† | 172.44 ns / 968 B | 111.41 ns / 496 B | 43.21 ns / 0 B† | 180.18 ns / 0 B† |
| 同一スコープで再取得して送信、0 段 | 31.33 ns / 0 B† | 42.81 ns / 0 B† | 72.58 ns / 192 B | 87.54 ns / 56 B | 64.77 ns / 0 B† | 68.26 ns / 0 B† |
| 同一スコープで再取得して送信、5 段 | 33.83 ns / 0 B† | 49.79 ns / 0 B† | 200.79 ns / 968 B | 134.07 ns / 496 B | 72.68 ns / 0 B† | 214.25 ns / 0 B† |
| スコープを作成し、1 回送信して破棄、5 段 | 89.59 ns / 344 B | 152.53 ns / 568 B | 283.86 ns / 1,352 B | 234.89 ns / 872 B | 594.29 ns / 1,712 B | 488.81 ns / 856 B |
| PublishAsync、16 件の購読処理が同期完了 | 173.53 ns / 0 B† | — | 1,110.20 ns / 4,392 B | 248.59 ns / 0 B† | 223.77 ns / 0 B† | 838.73 ns / 0 B† |
| 同期ストリームを 1,024 件列挙、5 段 | 28,539.49 ns / 0 B | 107,362.56 ns / 1,104 B | 215,704.55 ns / 3,496 B | 106,393.65 ns / 1,640 B | 103,153.34 ns / 1,104 B | 121,634.46 ns / 1,768 B |
| 非同期ストリームを 1,024 件列挙、5 段 | 196,487.17 ns / 0 B | 495,036.38 ns / 1,584 B | 791,215.54 ns / 4,456 B | 509,513.70 ns / 2,120 B | 485,066.70 ns / 1,584 B | 539,332.80 ns / 2,328 B |
| 同期ストリームを 16 件中 1 件で終了、5 段 | 118.17 ns / 0 B | 343.13 ns / 1,104 B | 887.49 ns / 3,496 B | 431.31 ns / 1,640 B | 357.72 ns / 1,104 B | 691.22 ns / 1,768 B |
| 非同期ストリームを 16 件中 1 件で終了、5 段 | 2,007.58 ns / <0.01 B | 4,609.61 ns / 1,583.35 B | 7,207.80 ns / 4,452.52 B | 4,760.79 ns / 2,119.24 B | 4,140.28 ns / 1,583.39 B | 6,265.85 ns / 2,326.95 B |
| 3 段中の最初で短絡、繰り返し | 2.08 ns / 0 B† | 5.71 ns / 0 B† | 107.29 ns / 552 B | 98.23 ns / 320 B | 36.33 ns / 0 B† | 133.13 ns / 288 B |
| 非同期フック成功、スコープ内の初回 | 878.47 ns / 792 B | 931.27 ns / 864 B | 1,867.95 ns / 1,616 B | 1,058.41 ns / 1,136 B | 1,022.42 ns / 920 B | 925.08 ns / 1,128 B |
| 非同期フック成功、繰り返し | 27.97 ns / 0 B† | 55.30 ns / 0 B† | 209.28 ns / 768 B | 151.40 ns / 320 B | 78.78 ns / 0 B† | 229.73 ns / 360 B |
| 非同期フックの最外段で失敗、初回 | 5,237.74 ns / 1,656 B | 10,479.06 ns / 4,168.10 B | 8,557.44 ns / 3,712.20 B | 7,598.02 ns / 3,544.13 B | 7,962.07 ns / 3,328 B | 12,880.81 ns / 5,208.22 B |

[.NET 10 と .NET 11 の比較と測定条件](benchmarks/README.ja.md) · [丸める前の測定値](docs/benchmarks/2.1.0/comparison.json) · [変更履歴](CHANGELOG.md) · [問題の報告](https://github.com/Htkym/zendiator/issues) · [MIT ライセンス](LICENSE)
