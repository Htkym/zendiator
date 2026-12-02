# Zendiator

[English](README.md)

Zendiatorはソースジェネレーターを使った.NETとC#向けのプロセス内メディエーターライブラリです。Mediatorパターンを実装しており、ビルド時にリクエストとハンドラーを結び付けて `Microsoft.Extensions.DependencyInjection` の登録コードを生成します。`SendAsync` でリクエストを送り、`PublishAsync` で購読者に通知し、`StreamAsync` で非同期ストリームを読み取れます。MediatRの代替として使え、移行方法は[MediatRからの移行手順](docs/migrating-from-mediatr.ja.md)を参照してください。

.NET 11とC# 15の名前付きリクエスト Union に対応しています。通常のリクエスト、通知、Streamは.NET 11を使わずに.NET 10とC# 14でそのまま動作します。

[名前付きリクエスト Union](#名前付きリクエスト-union)・[最初のリクエストを送る](#最初のリクエストを送る)・[性能](#性能)・[MediatRからの移行手順](docs/migrating-from-mediatr.ja.md)・[Windows x64で検証したNative AOT構成（英語）](docs/release/known-limitations.md#native-aot-and-dispatch-boundaries)

## 名前付きリクエスト Union

.NET 11とC# 15では、名前付き構成 `AddZendiator<TComposition>` の中で `RequestUnion<TUnion>()` を1回登録すると、複数のケース型をまとめた名前付きリクエスト Union を扱えます。Unionに含める各ケースはpublicかつ非null許容で互いに重ならず、同じ戻り値の型を返すことが条件です。各ケースのハンドラーと必要なパイプラインを型付き `SendAsync` ルートとして登録しておけば、Union専用の送信メソッドは使わずに通常の `await mediator.SendAsync(request)` でUnionの値を送り、実際に入っているケースに対応する型付きハンドラーとパイプラインへ振り分けられます。なお、空のUnionを渡した場合は `ArgumentException` を投げます。

この構成では、呼び出し側が参照型と構造体のリクエストを1つのUnion型として共通の `SendAsync` 呼び出しへまとめつつ、ハンドラーやパイプラインの登録はケース単位で分けられる点が利点です。下の[名前付きリクエスト Union サンプル](samples/Zendiator.Sample.RequestUnions/)の [Program.cs](samples/Zendiator.Sample.RequestUnions/Program.cs) では、`RegisterHousehold` と `ImportHousehold` の両方にハンドラーを登録し、`ImportHousehold` にだけ `TrimImportedName` パイプラインを設定しています。`samples/Zendiator.Sample.RequestUnions` ディレクトリで `dotnet run Program.cs` を実行すると動作を確認できます。[1.1.0リリースノート（英語）](docs/release/1.1.0-release-notes.md)

```csharp
services.AddZendiator<App>(static configuration =>
{
    configuration.RequestUnion<RegistrationRequest>();
    configuration.Handlers<RegisterHousehold>(DispatchFamily.SendAsync, typeof(RegisterHouseholdHandler));
    configuration.Handlers<ImportHousehold>(DispatchFamily.SendAsync, typeof(ImportHouseholdHandler));
    configuration.Pipeline<ImportHousehold>(DispatchFamily.SendAsync, Stage.Hook<TrimImportedName>());
});

await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

RegistrationRequest request = new RegisterHousehold("Ada");
Print(await mediator.SendAsync(request));
request = new RegisterHousehold("   ");
Print(await mediator.SendAsync(request));
request = new ImportHousehold(" ");
Print(await mediator.SendAsync(request));
```

```csharp
[ZendiatorComposition("requestUnions")]
public sealed class App;

public union RegistrationRequest(RegisterHousehold, ImportHousehold);
public union RegistrationOutcome(HouseholdId, ValidationError);

public sealed record RegisterHousehold(string Name) : IRequest<RegistrationOutcome>;
public readonly record struct ImportHousehold(string Name) : IRequest<RegistrationOutcome>;
```

## 性能

Windows 11 x64上でBenchmarkDotNet 0.15.8を使い、Releaseビルド、既定のJIT、ワークステーションGCで測定しました。各表は採用候補 `290b7a57` のソースビルドを対象に、.NET 10.0.14と.NET 11.0.0のそれぞれについて、正順と逆順の未丸め値をライブラリごとに等重みで平均し、時間を ns/op、割り当て量を B/op で示しています。Notificationの `Immediate.Handlers` は対象外のため `N/A` としています。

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

この数値は56の方向別セルを集計した点推定値で、既存 `r7` から再利用した45件、初回 `r7` と後続追試を組み合わせた10件、新規正順比較1件から成ります。採用候補 `290b7a57` のみを使い、別扱いの `3038aad` の測定値は含めていません。新規正順の初回で `Immediate.Handlers` と `Zendiator` を先に実行した経緯や、別ビルド間の比較、ジョブごとの不確かさと有意差との違いについては[測定条件と実行手順](benchmarks/README.ja.md#測定の来歴と解釈)を参照してください。

[測定条件と実行手順](benchmarks/README.ja.md)・[1.1.0の比較データ（JSON）](docs/benchmarks/1.1.0/comparison.json)・[1.1.0公開データディレクトリ](docs/benchmarks/1.1.0/)・[1.0.1の測定結果（CSV）](benchmarks/results/f2973af-representative-summary.csv)

## インストール

通常のリクエスト、通知、Streamは.NET 10とC# 14で使えます。名前付きリクエスト Union を使う場合は.NET 11とC# 15が必要です。プロジェクトに次のNuGetパッケージを追加してください。

```shell
dotnet add package Zendiator --version 1.1.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

`Zendiator` パッケージにはソースジェネレーターが含まれ、依存パッケージとして `Zendiator.Abstractions` が入ります。リクエストやハンドラーのインターフェイスだけを共有するプロジェクトでは、`Zendiator.Abstractions` を単独で参照できます。アプリ全体で `Zendiator`、`Zendiator.Abstractions`、任意の `Zendiator.CodeFixes` のバージョンを揃えてください。[更新手順](docs/upgrading.ja.md)・[互換性とライフタイム（英語）](docs/release/known-limitations.md)

## 最初のリクエストを送る

次のコードをコンソールアプリの `Program.cs` に書いて実行すると、`Hello, Ada` と表示されます。

```csharp
using GettingStarted.Generated.App;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.DependencyInjection;

namespace GettingStarted;

public static class Program
{
    public static async Task Main()
    {
        var services = new ServiceCollection();
        services.AddZendiator<App>(c =>
            c.Handlers<Greet>(DispatchFamily.SendAsync, typeof(GreetHandler)));

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Console.WriteLine(await mediator.SendAsync(new Greet("Ada")));
    }
}

[ZendiatorComposition("gettingStarted")]
public sealed class App;

public sealed record Greet(string Name) : IRequest<string>;

[Handler]
public sealed class GreetHandler : IRequestHandler<Greet, string>
{
    public ValueTask<string> HandleAsync(Greet request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new($"Hello, {request.Name}");
    }
}
```

生成された `IZendiator` には、リクエストの型に対応したメソッドがあります。フックやミドルウェアを特定の順序で使うときは `Pipeline` に登録します。DIのスコープはリクエストの完了まで、ストリームの場合は列挙子を破棄するまで保持してください。[導入ガイド](docs/getting-started.ja.md)・[実行できるサンプル](samples/Zendiator.Sample.GettingStarted/)

## 用途に合うメソッドを選ぶ

| 用途 | 呼び出し方 |
|---|---|
| 結果を1つ受け取る | `Send` または `SendAsync` |
| 複数のハンドラーから結果を集める | `SendAll` または `SendAllAsync` |
| 購読者に順番に通知する | アセンブリ単位で登録して `PublishAsync` を呼ぶ |
| ストリームから1件ずつ読み取る | `StreamAsync` の結果を `await foreach` で列挙する |

`AddZendiator<App>` のように構成に名前を付けると、SendやStreamのパイプラインを明示できます。一つのMediatorでリクエスト送信と通知の両方を使うには、メッセージとハンドラーを含むアセンブリを `AddZendiator` に登録します。[リクエストを送って通知する例](docs/getting-started.ja.md#リクエストを送って通知する)

## ガイド

- [ストリームの実装、キャンセル、途中終了](docs/streaming.ja.md)
- [MediatRからの移行](docs/migrating-from-mediatr.ja.md)・[Zendiatorの更新](docs/upgrading.ja.md)
- [DIのライフタイム、互換性、Native AOTの対応範囲（英語）](docs/release/known-limitations.md)
- [構成の診断（英語）](docs/diagnostics/configuration.md)・[ハンドラー属性を補うIDEの修正機能（英語）](src/Zendiator.CodeFixes/README.md)

[.NET 11 の名前付きリクエスト Union サンプル（英語）](samples/Zendiator.Sample.RequestUnions/)・[リリースノート（英語）](docs/release/1.1.0-release-notes.md)・[MITライセンス](LICENSE)
