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

今回の環境では、Zendiator 2.0.0 は全 14 項目で平均処理時間が最短、メモリの割り当て量が最小（同率を含む）でした。先頭の 2 行は同期的に完了する `SendAsync` の測定値です。[実際に処理が中断する場合の測定結果](docs/benchmarks/2.0.0/report.md)も公開しています。

各セルは 1 操作あたりの平均時間とマネージドメモリの割り当て量です。Windows 11 x64、Intel Core Ultra 7 258V の高性能コア 4 個、.NET 11.0.1、Release ビルド、BenchmarkDotNet 0.15.8 で測定しました。ライブラリの実行順を交互に入れ替え、各項目を別プロセスで 6 回ずつ測定しました。横線は対応する機能がない項目です。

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

[.NET 10 と .NET 11 の比較と測定条件](benchmarks/README.ja.md) · [丸める前の測定値](docs/benchmarks/2.0.0/comparison.json) · [変更履歴](CHANGELOG.md) · [問題の報告](https://github.com/Htkym/zendiator/issues) · [MIT ライセンス](LICENSE)
