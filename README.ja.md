# .NET 10 と .NET 11 向けの C# メディエーター Zendiator 2.0

[English](README.md) · [NuGet](https://www.nuget.org/packages/Zendiator) · [1.x からの更新](docs/upgrading.ja.md) · [MediatR からの移行](docs/migrating-from-mediatr.ja.md) · [リリースノート](docs/release/2.0.0-release-notes.md)

Zendiator は CQRS のコマンドやクエリ、通知、非同期ストリームを同じプロセス内で処理するメディエーターです。Native AOT に対応しており、MediatR の代替として MIT ライセンスで利用できます。

Roslyn のソースジェネレーターがビルド時に `AddZendiator` の登録を読み取り、ハンドラーごとに `IZendiator` のメソッドを生成します。ジェネリックなミドルウェアの型引数もルートごとに決まります。アプリを起動する前に[実行計画](docs/diagnostics/configuration.md#execution-plan)で呼び出し順を確認できます。

## インストール

.NET 10 と C# 14 以降を使います。C# 15 の `union` を使う場合は .NET 11 SDK が必要です。メディエーターを登録するプロジェクトに `Zendiator` を追加します。コンソールアプリには DI コンテナーも追加してください。

次のコマンドでは 2.0.0 を取得できる NuGet ソースを使います。チェックアウトしたソースをそのまま試す場合は[ホストや注文 API の実行手順](samples/README.md#build-from-the-checkout)を参照してください。

```sh
dotnet new console -n FirstRequest -f net10.0
cd FirstRequest
dotnet add package Zendiator --version 2.0.0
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

## 用途に合う API を選ぶ

| 用途 | Zendiator 2.0 の API |
| --- | --- |
| クエリやコマンドを 1 つのハンドラーに送る | [`SendAsync`、同期の `Send`](docs/dispatch.ja.md) |
| 複数のハンドラーから順に結果を集める | [`SendAllAsync`、`SendAll`](docs/dispatch.ja.md#複数のハンドラーを順に呼ぶ) |
| アプリ内の購読者にイベントを通知する | [`PublishAsync`、同期の `Publish`](docs/pipelines.ja.md#イベントを通知する) |
| 非同期ストリームを読み取る、途中で止める | [`StreamAsync` と `await foreach`](docs/streaming.ja.md) |
| 入力検証、計測、再試行、キャッシュを追加する | [`[Middleware]` のコールバックと `IMiddleware<TRequest, TResponse>`](docs/pipelines.ja.md) |
| 成功と入力エラーを型で区別して返す | [C# 15 の応答 Union と `UnionOutcome<T>`](docs/unions.ja.md) |
| デシリアライズしたリクエストを登録済みの型に限って送る | [`TrySendAsync`、`SendObjectAsync`](docs/aspnetcore.ja.md#outbox-のメッセージを再送する) |

モジュールごとに構成を分けるには `AddZendiator<TModule>()` を使います。どちらの登録方法でも、[ハンドラーの選択と DI の設定](docs/dispatch.ja.md)は共通です。[サンプル一覧](samples/README.md)から各 API を試せます。

## NuGet パッケージ

| パッケージ | 追加するプロジェクト |
| --- | --- |
| [Zendiator](src/Zendiator/README.md) | `AddZendiator` を呼ぶアプリやモジュール。ランタイム、ジェネレーター、診断機能を含みます。 |
| [Zendiator.Abstractions](src/Zendiator.Abstractions/README.md) | メッセージを定義したりハンドラーを実装したりする共有ライブラリ |
| [Zendiator.AspNetCore](src/Zendiator.AspNetCore/README.md) | リクエストを POST で受け付ける ASP.NET Core Minimal API |
| [Zendiator.Testing](src/Zendiator.Testing/README.md) | ミドルウェアを含めてハンドラーをテストし、内部の呼び出しだけを差し替えるテストプロジェクト |
| [Zendiator.CodeFixes](src/Zendiator.CodeFixes/README.md) | ハンドラーの追加や 1.x からの移行に Roslyn のコード修正を使うプロジェクト |

## ASP.NET Core Minimal API と Native AOT

[注文 API](samples/Zendiator.Sample.Api/Program.cs) は `[MapPost("/api/orders")]` を付けたリクエストを `app.MapZendiatorEndpoints()` で公開します。数量が 1 未満の場合は、注文番号を発行する前にミドルウェアが処理を止めます。応答の Union に合わせて 201、400、403 のいずれかを返します。入力エラーの型が Union に含まれていないと、ビルド時に `ZEN2010` が出ます。

[連携ガイド](docs/aspnetcore.ja.md)では System.Text.Json で保存した Outbox のメッセージを再送し、OpenTelemetry でトレースやメトリクスを収集します。発行前に [Native AOT の要件](docs/release/known-limitations.md#native-aot)を確認してください。

## .NET メディエーターの性能比較

2.1.0 と 2.0.0 の差や Pub/Sub の測定値は、[バージョン間の比較](benchmarks/README.ja.md)で確認できます。

この環境では、Zendiator 2.1.0 は [.NET 10.0.16](benchmarks/README.ja.md#net-10016) と .NET 11.0.1 の両方で全 14 項目の平均処理時間が最短、割り当て量が最小でした。割り当て量が同率最小だったのは .NET 10 で 7 項目、.NET 11 で 7 項目です。最初の 2 行は同期的に完了する `SendAsync` です。 Union の生成と送信は [.NET 10](docs/benchmarks/2.1.0/report-net10.ja.md) と [.NET 11](docs/benchmarks/2.1.0/report.ja.md) で別に測定しました。

各セルは 1 操作あたりの平均時間とマネージドメモリの割り当て量です。Windows 11 x64、Intel Core Ultra 7 258V の高性能コア 4 個、.NET 11.0.1、Release ビルド、BenchmarkDotNet 0.15.8 で測定しました。ライブラリの実行順を交互に入れ替え、各項目を別プロセスで 6 回ずつ測定しました。横線は対応する機能がない項目です。† は丸める前の割り当て量が同率最小だったライブラリです。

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

[.NET 10 と .NET 11 の比較と測定条件](benchmarks/README.ja.md) · [丸める前の測定値](docs/benchmarks/2.1.0/comparison.json) · [変更履歴](CHANGELOG.md) · [問題の報告](https://github.com/Htkym/zendiator/issues) · [MIT ライセンス](LICENSE)
