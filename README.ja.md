# Zendiator

[English](README.md) · [1.x からの更新](docs/upgrading.ja.md) · [MediatR からの移行](docs/migrating-from-mediatr.ja.md)

Zendiator は、.NET アプリ内のリクエスト、通知、ストリームを処理する C# コードを生成します。ビルド時にハンドラーとミドルウェアの組み合わせを検査し、ルートごとに型引数と呼び出し順を決めます。アプリ全体で使う場合も、モジュールごとに分ける場合も、登録方法は共通です。

## インストール

.NET 10 と C# 14 以降を使います。`AddZendiator` を呼ぶプロジェクトに `Zendiator` を追加してください。契約、HTTP エンドポイント、テスト、コード修正に使うパッケージは[一覧](docs/release/2.0.0-release-notes.md#package-selection)で確認できます。

```sh
dotnet add package Zendiator --version 2.0.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

## リクエストを送る

次のコンソールアプリを実行すると `42` と表示されます。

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

`AddZendiator()` は、呼び出し元のアセンブリからハンドラーを探します。モジュールごとにルートを分けるには `AddZendiator<Commerce>()` を使います。どちらでも `ScanHandlers<T>()` でアセンブリを指定したり、`AddHandler<T>()` でハンドラーを選んだりできます。[入門ガイド](docs/getting-started.ja.md)では、クラスでハンドラーを実装し、ミドルウェアで入力を整えます。

## 入力エラーを結果として返す

C# 15 と .NET 11 では、成功とエラーを 1 つの Union 型で返せます。[注文 API](samples/Zendiator.Sample.Api/Program.cs) は、数量が 1 未満なら注文番号を発行する前に `ValidationFailed` を返します。戻り値の Union にその型が含まれていない場合は、ビルド時に `ZEN2010` が出ます。

```csharp
builder.Services.AddZendiator<Commerce>(c =>
{
    c.ScanHandlers<Commerce>();
    c.AddOpenMiddleware(typeof(PositiveQuantity<,>));
    c.UseOpenTelemetry();
});

public union OrderResult(OrderCreated, ValidationFailed, UnauthorizedError);

[Middleware]
public sealed class PositiveQuantity<TRequest, TResponse> where TRequest : struct, IQuantity
{
    private static readonly ValidationFailed Invalid = new();
    public ValidationFailed? Before(in TRequest command) => command.Quantity < 1 ? Invalid : null;
}
```

`Zendiator.AspNetCore` を追加すると、`[MapPost]` が付いたリクエストを `app.MapZendiatorEndpoints()` で公開できます。注文 API は作成に成功すると 201、入力が不正なら 400 と Problem Details、権限がない場合は 403 を返します。サンプルでは、永続化したコマンドの再送、トレース、メトリクスも NativeAOT で検証できます。

## 用途に合うメソッドを選ぶ

| 用途 | 生成される API |
| --- | --- |
| 1 つのハンドラーで処理する | `Send`、`SendAsync` |
| 複数のハンドラーの結果を順に集める | `SendAll`、`SendAllAsync` |
| 基底型やインターフェイスの購読者にも通知する | `Publish`、`PublishAsync` |
| 途中終了時にストリームを解放する | `StreamAsync` を `await foreach` で列挙 |
| デシリアライズしたリクエストを登録済みの型から選んで送る | `TrySendAsync`、`SendObjectAsync` |

入力を特定の型に限定したい場合は、[リクエストや通知の Union](docs/upgrading.ja.md) を使えます。[リクエスト Union のサンプル](samples/Zendiator.Sample.RequestUnions/)では、新規登録と取り込みの 2 種類を同じメソッドで送ります。

## 性能

Windows x64、.NET 11、Release ビルドで測定した 1 操作あたりの平均時間とマネージドメモリの割り当て量です。ライブラリの実行順を交互に入れ替え、各ケースを別プロセスで 6 回ずつ測定しました。横線は対応する機能がない項目です。小さな差は実行ごとのばらつきに含まれる場合があります。

| ケース | Zendiator 2.0.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Send / Behavior 0 | 0.88 ns / 0 B | 7.94 ns / 0 B | 37.01 ns / 192 B | 38.96 ns / 56 B | 30.12 ns / 0 B | 28.41 ns / 0 B |
| Send / Behavior 5 | 3.30 ns / 0 B | 16.28 ns / 0 B | 132.83 ns / 968 B | 83.07 ns / 496 B | 35.69 ns / 0 B | 160.17 ns / 0 B |
| 同じスコープで再取得して Send / Behavior 0 | 26.17 ns / 0 B | 32.91 ns / 0 B | 57.72 ns / 192 B | 67.90 ns / 56 B | 52.09 ns / 0 B | 55.92 ns / 0 B |
| 同じスコープで再取得して Send / Behavior 5 | 27.20 ns / 0 B | 37.80 ns / 0 B | 162.10 ns / 968 B | 109.31 ns / 496 B | 62.06 ns / 0 B | 178.35 ns / 0 B |
| 新規スコープで 1 回 Send して破棄 / Behavior 5 | 72.13 ns / 344 B | 122.77 ns / 568 B | 208.33 ns / 1,352 B | 182.54 ns / 872 B | 575.52 ns / 1,712 B | 418.51 ns / 856 B |
| 同期購読者 16 件への通知 | 137.92 ns / 0 B | — | 865.21 ns / 4,392 B | 194.85 ns / 0 B | 158.16 ns / 0 B | 676.41 ns / 0 B |
| ストリーム 1,024 件 / 5 段 / 同期 | 11,159.61 ns / 0 B | 88,736.20 ns / 1,104 B | 182,763.90 ns / 3,496 B | 89,633.34 ns / 1,640 B | 89,389.39 ns / 1,104 B | 106,101.77 ns / 1,768 B |
| ストリーム 1,024 件 / 5 段 / 非同期 | 325,638.50 ns / 0 B | 603,249.68 ns / 1,584 B | 1,003,522.19 ns / 4,456 B | 615,719.04 ns / 2,120 B | 622,308.34 ns / 1,584 B | 685,413.60 ns / 2,328 B |
| ストリーム 16 件中 1 件で終了 / 5 段 / 同期 | 86.19 ns / 0 B | 269.65 ns / 1,104 B | 733.42 ns / 3,496 B | 351.81 ns / 1,640 B | 288.06 ns / 1,104 B | 565.40 ns / 1,768 B |
| ストリーム 16 件中 1 件で終了 / 5 段 / 非同期 | 838.89 ns / <0.01 B | 1,651.38 ns / 1,582.49 B | 2,879.64 ns / 4,441.13 B | 1,845.67 ns / 2,117.69 B | 1,737.02 ns / 1,581.75 B | 2,413.07 ns / 2,323.31 B |
| 3 段の先頭で短絡 / 繰り返し | 1.55 ns / 0 B | 4.52 ns / 0 B | 88.04 ns / 552 B | 79.43 ns / 320 B | 28.74 ns / 0 B | 107.48 ns / 288 B |
| 非同期フック成功 / 初回 | 666.34 ns / 792 B | 775.06 ns / 864 B | 1,425.54 ns / 1,616 B | 885.73 ns / 1,136 B | 871.09 ns / 920 B | 782.75 ns / 1,128 B |
| 非同期フック成功 / 繰り返し | 21.94 ns / 0 B | 43.63 ns / 0 B | 166.40 ns / 768 B | 116.28 ns / 320 B | 59.85 ns / 0 B | 188.10 ns / 360 B |
| 最外段の非同期フック失敗 / 初回 | 5,831.22 ns / 2,032 B | 8,334.93 ns / 4,168.24 B | 7,221.68 ns / 3,712.19 B | 6,182.15 ns / 3,544.13 B | 6,253.78 ns / 3,328 B | 9,810.03 ns / 5,208.29 B |

[.NET 10 と .NET 11 の比較](benchmarks/README.ja.md) · [丸める前の測定値](docs/benchmarks/2.0.0/comparison.json) · [非同期処理の中断、ストリーム、スコープの測定](docs/benchmarks/2.0.0/report.md)

## ガイド

- [ミドルウェア、通知、テスト](docs/pipelines.md) · [ストリームのキャンセルと解放](docs/streaming.ja.md)
- [構成の診断と実行計画](docs/diagnostics/configuration.md) · [IDE での修正と移行](src/Zendiator.CodeFixes/README.md)
- [互換性と NativeAOT](docs/release/known-limitations.md) · [リリースノート](docs/release/2.0.0-release-notes.md) · [MIT ライセンス](LICENSE)
