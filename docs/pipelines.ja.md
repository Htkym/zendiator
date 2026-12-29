# Zendiator 2.2 のミドルウェア、通知、テスト

[English](pipelines.md) · [登録と呼び出し](dispatch.ja.md) · [ストリーム](streaming.ja.md) · [応答の Union](unions.ja.md)

## ミドルウェアを選ぶ

[入門ガイド](getting-started.ja.md)と同じパッケージを使ったコンソールアプリです。登録時の条件式で請求書に関するリクエストを選び、ハンドラーを呼ぶ前に `Adjust` が 20 を 21 に変えます。`Multiply` はメッセージの属性で指定した倍率を使って結果を 2 倍にするので、`42` と表示されます。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(c =>
    c.UseMiddleware<Adjust>(when: static route => route.IsAssignableTo<IInvoice>()));
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
Console.WriteLine(await mediator.SendAsync(new ReadInvoice(20)));

public interface IInvoice;

[Scale(2)]
public sealed record ReadInvoice(int Number) : IRequest<int>, IInvoice;

[Handler]
public sealed class Read : IRequestHandler<ReadInvoice, int>
{
    public ValueTask<int> HandleAsync(ReadInvoice request, CancellationToken token)
        => new(request.Number);
}

[Middleware]
public sealed class Adjust
{
    public ReadInvoice Before(ReadInvoice request) => request with { Number = request.Number + 1 };
}

[Middleware(typeof(Multiply))]
public sealed class ScaleAttribute(int factor) : Attribute
{
    public int Factor { get; } = factor;
}

[Middleware]
public sealed class Multiply
{
    public int After(ReadInvoice request, int result, ScaleAttribute settings)
        => result * settings.Factor;
}
```

XML ドキュメントを表示できるエディターで、上の例の `SendAsync` にポインターを合わせてください。`Adjust`、`Multiply`、`Read.HandleAsync` のリンクから、それぞれの実装を開けます。`IZendiator` と `Mediator` の型付きオーバーロードには、ミドルウェア、ハンドラー、`Cascaded` の配信先、適用された最適化が表示されます。インターフェイスを明示的に実装している場合は、実装クラスとインターフェイスのメソッドへのリンクを使います。

全ルートを見比べるには、[実行計画](diagnostics/configuration.ja.md#実行計画)を有効にして `obj/ZendiatorPlan.md` を開きます。表と図で HTTP の応答コードや後続の配信先も確認できます。

ジェネレーターはビルド時に `IsAssignableTo<T>()` を評価し、型引数の制約を調べます。ジェネリックなミドルウェアを `c.AddOpenMiddleware(typeof(Timing<,>))` のように登録すると、ジェネレーターがルートごとに型引数を決めます。型引数が 1 つならリクエストの型、2 つならリクエストの型と結果の型を順に使います。

設定値が不要なら、メッセージやハンドラーに `[UseMiddleware<Audit>]` を付けます。独自の属性を使う場合、生成コードはコンストラクター引数と名前付き定数で属性を初期化します。同じルートで属性を再利用するため、コールバック内では値を変更しないでください。

## コールバックの順序と状態

開始時には構成、メッセージ、ハンドラーに指定した順でミドルウェアを呼びます。終了時は逆順です。通知に指定したミドルウェアは配信全体に、購読者に指定したものはその購読者だけに適用されます。

| コールバック | 役割 |
| --- | --- |
| `Before` | リクエストを確認します。変更後のリクエスト、後で使う状態、[検証結果](unions.ja.md)を返せます。 |
| `After` | 成功時に結果を受け取ります。変更後の結果を返すこともできます。 |
| `OnError` | 失敗時に例外を受け取ります。別の例外を送出しない限り、元の例外が呼び出し元に伝わります。 |
| `Finally` | 終了時に呼ばれます。`Exception?` や `SendExitInfo` で成否を確認できます。 |
| `Accept`、`Map` | 内側の段から順に[ストリームの要素](streaming.ja.md)を選別、変換します。 |

処理の中断を伴う場合は、非同期ルートで `BeforeAsync`、`AfterAsync`、`OnErrorAsync`、`FinallyAsync` を使います。非同期ルートでは同期のコールバックも使えます。同期ルートでは同期のコールバックを使ってください。

複数の段でリクエストを置き換えた場合、各段の終了処理にはその段が次に渡した値が届きます。同じオブジェクトを直接書き換えると、ほかの段からも変更が見えます。キャンセル可能なトークンを渡した場合、`Before` が成功して処理を続けるたびにキャンセルを確認します。

コールバック間で状態を共有するには、`Before` でリクエストや結果と異なる型の値を返し、終了処理でその値を受け取ります。状態の取得に失敗すると既定値が渡される場合があります。終了処理は既定値でも動作するようにしてください。

取得済みの状態は、失敗時も `Finally` の後にパイプラインが破棄します。破棄方法が 2 つある場合、非同期ルートは `DisposeAsync` を優先します。後処理で別の例外が発生すると、元の例外に代わって呼び出し元に届くことがあります。

## 結果をキャッシュする、呼び出しを再試行する

後続の処理を呼ぶかどうかを決めるには `IMiddleware<TRequest, TResponse>` を使います。先ほどの例では辞書を `IReadOnlyDictionary<int, int>` として登録し、`Read` に `[UseMiddleware<ReadCache>]` を付けます。辞書のキーは `Adjust` が変更した後の請求書番号です。

```csharp
[Middleware]
public sealed class ReadCache(IReadOnlyDictionary<int, int> values)
    : IMiddleware<ReadInvoice, int>
{
    public ValueTask<int> InvokeAsync<TNext>(ReadInvoice request, TNext next, CancellationToken token)
        where TNext : struct, IContinuation<ReadInvoice, int>
        => values.TryGetValue(request.Number, out var value)
            ? new(value)
            : next.InvokeAsync(request, token);
}
```

辞書に値がある場合はハンドラーを省略します。外側の `Multiply` は引き続き結果を 2 倍にします。再試行するときは、前の `ValueTask` の完了を一度だけ待ってからトークンを渡して `next.InvokeAsync` を再び呼びます。安全に繰り返せる操作だけを再試行してください。同期ルートでは `ISyncMiddleware` と `ISyncContinuation` を使います。[ComposedApp](../samples/Zendiator.Sample.ComposedApp/Program.cs) ではキャッシュと再試行を組み合わせています。

## イベントを通知する

`PublishAsync` は同期と非同期の両方の購読者を呼び、`Publish` は同期の購読者を呼びます。非同期の購読者しかいないイベントには `PublishAsync` を使います。

次の .NET 11 と C# 15 の例では `Audit 42`、`Send 42`、`Audit 43` の順で表示されます。基底型の購読者には派生型の通知も届きます。インターフェイスを購読した場合も同様です。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(c => c.NotificationUnion<Events>());
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

Events placed = new Placed(42);
await mediator.PublishAsync(placed);
mediator.Publish(new Shipped(43));

public abstract record OrderEvent(int Id) : INotification;
[Notification(Strategy = PublishStrategy.SequentialContinueAndAggregate)]
public sealed record Placed(int Id) : OrderEvent(Id);
public sealed record Shipped(int Id) : OrderEvent(Id);
public union Events(Placed, Shipped);

[Handler, HandlerOrder(-1)]
public sealed class Audit : ISyncNotificationHandler<OrderEvent>
{
    public void Handle(in OrderEvent notification, CancellationToken token)
        => Console.WriteLine($"Audit {notification.Id}");
}

[Handler]
public sealed class Receipt : INotificationHandler<Placed>
{
    public ValueTask HandleAsync(Placed notification, CancellationToken token)
    {
        Console.WriteLine($"Send {notification.Id}");
        return default;
    }
}
```

具象型か登録済みの Union のケースを渡すと、該当するルートが選ばれます。ジェネリックな呼び出しでは `where TNotification : INotification` の制約を付けて `Publish<TNotification>(in notification)` を使えます。`TNotification` には登録したイベントの型を指定してください。

`HandlerOrder` の値が小さい購読者から呼び出します。同じ値の場合はハンドラーの完全修飾名で順序が決まります。配信方法は呼び出し時の `strategy:` を優先し、省略時は `[Notification(Strategy = ...)]`、`c.PublishStrategy` の順に参照します。

| 配信方法 | 購読者が失敗した場合の動作 |
| --- | --- |
| `SequentialStopOnFirstError` | 既定の方法です。最初の失敗で中断し、例外を呼び出し元に渡します。 |
| `SequentialContinueAndAggregate` | 残りの購読者も順に呼び、例外を `AggregateException` にまとめます。 |
| `ParallelWhenAll` | 購読者の処理を順に開始し、すべての完了を待って例外をまとめます。同期処理は呼び出したスレッドで実行します。 |

並行実行する購読者は同じスコープを共有します。たとえば、複数の購読者が同じ `DbContext` を使う場合は逐次実行を選んでください。ビルド時に並列配信と分かるルートで Scoped サービスを共有すると、[ZEN2015](diagnostics/configuration.ja.md#ライフタイムの確認) が警告します。呼び出し時に `strategy:` で変更する場合は、別途確認してください。[実行順、失敗、並行実行のテスト](../tests/Zendiator.V2.Tests/NotificationTests.cs)で動作を確認できます。

## ハンドラーをテストする

[Zendiator.Testing の例](../src/Zendiator.Testing/README.md)では DI コンテナーを構築せずに生成済みのルートを実行します。`ZendiatorTest.Create<THandler>` にコレクション式でミドルウェアを渡し、`ZendiatorSpy.Replace` で内部のリクエストの応答を差し替えます。`spy.Calls` には呼び出しが順に記録されます。

DI からの取得と破棄を調べる場合はアプリのスコープを使います。ルートごとの呼び出し順は[実行計画](diagnostics/configuration.ja.md#実行計画)、実行時の動作は[トレースとメトリクス](aspnetcore.ja.md)で確認できます。

## コールバックの引数にサービスを注入する

`Before(Invoice request, IClock clock, IAudit? audit)` のように、リクエストの後にサービスを指定できます。トークン、例外、終了情報、属性の設定、結果、状態を優先し、残りのサービスを現在のスコープから解決します。null 許容の参照型は未登録でも使えます。対応する役割のないプリミティブ型は指定できません。対象のメッセージは[ルートの述語](dispatch.ja.md#登録をモジュールにまとめる)で選べます。

`sync-split` のルートでは、処理の開始時とハンドラーの呼び出し時に同期完了を確認します。中断時は終了処理をプールされた継続に一度だけ引き継ぎます。終了処理が非同期の場合や状態を非同期で破棄する場合は、単一の非同期メソッドで処理します。

## 後続のメッセージを送る

静的ハンドラーは `Cascaded` をそのまま返すか、`Task` または `ValueTask` に包んで返せます。呼び出し側が受け取るのは応答だけです。次の例では `SendAsync` の戻り値が `ValueTask<int>` になります。

```csharp
public sealed record Saved(int Id) : INotification;
public sealed record Save(int Id) : IRequest<int>
{
    [Handler]
    public static ValueTask<Cascaded<int, Saved>> HandleAsync(Save request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new(new Cascaded<int, Saved>(request.Id, new Saved(request.Id)));
    }
}
```

2 件を返すときは `Cascaded<TResponse,TFirst,TSecond>` を使います。`null` のメッセージは送りません。構造体を省略可能にするには、型引数に null 許容の構造体を指定します。

| メッセージ | 送信のタイミング |
| --- | --- |
| `[GenerateRequestJsonPolymorphism]` 付きの基底型を持つ | 非同期ルートで、ハンドラー直後かつコミット前に、登録済みの `IOutboxSink.EnqueueAsync<TMessage>` の完了を待ちます。 |
| `INotification` | 最外側の処理が正常終了してから静的ハンドラーと、設定した場合は[動的な購読者](pubsub.ja.md)にも通知します。 |
| `IRequest`、`ISyncRequest` | 正常終了後に登録済みルートへ送信します。非同期の要求には非同期の親ルートが必要です。 |
| その他 | `UsePubSub()` を有効にして、対応する同期または非同期のトピックへ直接配信します。 |

トランザクションを管理するミドルウェアを使うと、Outbox にメッセージを登録した後、購読者に通知が届く前にコミットできます。トランザクションと永続化先はアプリ側で用意します。コミット後に購読者の処理が失敗しても、元の処理は確定済みです。後続処理を再実行しても結果が重複しないようにしてください。[順序のテスト](../tests/Zendiator.V2.Tests/CascadingTests.cs)も参照できます。

## 検証や変換を組み込む

リクエストを検証するには [ZenValidation.Zendiator](https://www.nuget.org/packages/ZenValidation.Zendiator)、応答やストリームの要素を変換するには [ZenMapper.Zendiator](https://www.nuget.org/packages/ZenMapper.Zendiator) を使えます。動的なトピックへの配信前に値を検証する場合は [ZenValidation.Zendiator.PubSub](https://www.nuget.org/packages/ZenValidation.Zendiator.PubSub) を使います。導入前に各パッケージの対応バージョンを確認してください。

## 本番ハンドラーをテストする

`ZendiatorTest.Create<THandler>` は、生成済みの `IZendiator` をコンストラクターで受け取るハンドラーにプロキシを渡します。スパイで呼び出しを記録し、差し替えのない要求は実際の生成ルートに渡します。`Replace` に加えて `ReplaceSync`、`ReplacePublish`、`ReplacePublishAsync`、`ReplaceStream` が使えます。Pub/Sub を参照すると、`spy.Publisher<T>()` で配信したメッセージを記録できます。`spy.Observe(subscriber)` で受信を記録する場合は、購読の終了時に戻り値を破棄してください。[テスト例](../tests/Zendiator.V2.Tests/TestingTests.cs)
