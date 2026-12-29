# プロセス内のイベントを購読する

[English](pubsub.md) · [静的な通知](pipelines.ja.md#イベントを通知する) · [HTTP エンドポイント](aspnetcore.ja.md)

`Zendiator.PubSub` を使うと、実行中に購読を開始したり解除したりできます。配信範囲は同じプロセス内です。再起動するとメッセージは消えます。永続化が必要な場合は、[Outbox](pipelines.ja.md) をアプリの保存先に接続してください。

## ジョブを指定して進捗を受け取る

.NET 10 または .NET 11 と C# 14 以降のコンソールアプリにパッケージを追加し、`Program.cs` を次の内容に置き換えます。

```sh
dotnet add package Zendiator --version 2.2.0
dotnet add package Zendiator.PubSub --version 2.2.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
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
using var subscription = subscriber.Subscribe("export", percent => Console.WriteLine($"{percent}%"), replayLatest: true);
await publisher.PublishAsync("import", 50);
await publisher.PublishAsync("export", 75);
```

購読を始めた時点で `25%` が表示され、同じキーの次の配信で `75%` が表示されます。`import` の進捗は別のキーなので届きません。

## 配信方法を選ぶ

| 配信方法 | 配信側 | 購読側 |
| --- | --- | --- |
| 非同期 | `IPublisher<T>.PublishAsync` | `ISubscriber<T>.Subscribe`、`SubscribeAsync`、`StreamAsync` |
| 同期 | `ISyncPublisher<T>.Publish` | `ISyncSubscriber<T>.Subscribe` |

キーのないトピックでは `await publisher.PublishAsync(message)` で配信します。この呼び出しは `ValueTask` に暗黙変換できる `PublishOperation` を返します。`await` は一度だけ行ってください。複数箇所で完了を待つには、一度だけ `AsTask()` を呼び、返されたタスクを共有します。キャンセルトークンや配信戦略を渡すと、戻り値は `ValueTask` です。配信元を自作する場合は、`ValueTask` を返すメソッドだけを実装すれば使えます。

キー付きの場合は型引数を `<TKey, T>` にし、各メソッドの先頭引数にキーを渡します。キーに `null` は使えません。同期と非同期では購読先が分かれます。明示的に登録するには `AddTopic`、`AddKeyedTopic`、`AddSyncTopic`、`AddSyncKeyedTopic` を使います。ジェネレーターは呼び出し側のプロジェクトで型引数が確定したインターフェイスを検出し、DI に登録します。別のアセンブリからしか参照しない型は、Native AOT で使えるよう明示的に登録してください。

戻り値の `PubSubSubscription` を保持し、購読が終わったら破棄します。コピーしたハンドルも同じ購読を指します。二重に破棄しても問題ありません。戻り値を受け取らずに捨てると ZEN2030 が警告します。ブロックの終了時に購読を解除する場合は、[Zendiator.CodeFixes](../src/Zendiator.CodeFixes/README.md) で `using var` を追加できます。スコープの破棄まで購読を続ける場合は `_ =` で意図を示せます。

## 購読期間とキューの容量を決める

- 既定の Scoped では、HTTP リクエストや Blazor の回線ごとに購読先が分かれます。Singleton はスコープ間で共有します。共有キーへのアクセスを許可する前に利用者の権限を確認してください。子スコープから登録した購読は、Singleton でもそのスコープの破棄時に解除されます。
- 最新値を受け取るには、トピックと購読の両方で `replayLatest` を有効にします。キーごとに最新の 1 件をトピックの破棄まで保持します。無効なら最後の購読を解除した時点でキーを削除します。未設定のトピックに再配信を求めると `InvalidOperationException` が発生します。
- フィルターには `in T` を渡します。コールバックの実行中は購読管理用のロックを解放します。解除した時点で未開始のコールバックは呼ばれません。実行中の処理は完了できます。初回の再配信が非同期で中断した後に失敗すると、その購読は自動的に解除されます。
- 列挙子ごとに専用のキューを作ります。キャンセルするか列挙子を破棄すると購読が終わります。容量が 0 の場合は 64 件です。負の値は指定できません。

| `PubSubOverflowPolicy` | キューが満杯になった場合 |
| --- | --- |
| `Wait`（既定） | 空きができるまで配信側が待ちます。 |
| `DropOldest` | 最も古い項目を捨てて新しい項目を入れます。 |
| `DropWrite` | 届いた項目を捨てます。 |
| `FailSubscriber` | 購読を解除し、残りの項目を読み終えた時点で `PubSubOverflowException` を返します。 |

## 静的な通知を転送する

`OrderPlaced : INotification` を配信する構成で、次のように転送を有効にします。

```csharp
services.AddZendiatorPubSub(o => o.AddTopic<OrderPlaced>(ServiceLifetime.Singleton));
services.AddZendiator(c =>
{
    c.AddNotification<OrderPlaced>();
    c.UsePubSub();
});
```

静的ハンドラーが正常終了すると、`PublishAsync` は非同期のトピックへ、`Publish` は同期のトピックへ同じ戦略で転送します。トピックへ直接配信したときは静的ハンドラーを呼びません。

`SequentialStopOnFirstError` は最初の失敗で止まります。`SequentialContinueAndAggregate` は順に実行し、最後にエラーをまとめて返します。`ParallelWhenAll` は非同期コールバックを開始してから全件の完了を待ちます。同期コールバックはその場で実行します。`EnableTelemetry` または転送側の `UseOpenTelemetry()` を有効にすると、`Zendiator` メーターの `zendiator.pubsub.subscriptions` と `zendiator.pubsub.published` で購読数と配信数を確認できます。

## SSE でブラウザーに配信する

`Zendiator.AspNetCore` を追加します。HTTP リクエストの外から配信するため、`services.AddZendiatorPubSub(o => o.AddKeyedTopic<int, int>(ServiceLifetime.Singleton))` でトピックを共有します。`services.AddZendiator()` と `app.MapZendiatorEndpoints()` を呼び、Native AOT では JSON コンテキストに `int` を登録してください。

```csharp
[MapSse("/jobs/{id}/events", EventType = "progress")]
public sealed record Watch(int Id) : IStreamRequest<int>;

[Handler]
public sealed class ProgressFeed(ISubscriber<int, int> topics) : IStreamHandler<Watch, int>
{
    public IAsyncEnumerable<int> Handle(Watch request, CancellationToken token) =>
        topics.StreamAsync(request.Id, cancellationToken: token);
}
```

`await publisher.PublishAsync(7, 42)` を呼ぶと、`/jobs/7/events` に接続したクライアントへイベントが届きます。切断時に読み取りがキャンセルされ、購読も解除されます。エンドポイントの設定は [ASP.NET Core ガイド](aspnetcore.ja.md)を参照してください。
