# MediatR から機能単位で移行する

[English](migrating-from-mediatr.md) · [最初のリクエスト](getting-started.ja.md)

まずリクエストとハンドラーを一組選びます。移行中は同じホストに両ライブラリを登録できます。型名が重複する箇所には名前空間を付け、リクエストごとに呼び出し先を一つに決めて二重実行を防ぎます。

| 用途 | Zendiator 2.0 |
| --- | --- |
| 応答があるリクエスト | `IRequest<T>`、`IRequestHandler<TRequest,T>`、`SendAsync` |
| 応答がないコマンド | `IRequest`、`IRequestHandler<TRequest>`、`SendAsync` |
| 同期計算 | `ISyncRequest<T>`、`ISyncRequestHandler<TRequest,T>`、`Send` |
| 複数の結果 | `IMultiRequest<T>` と `SendAllAsync`、または同期版 |
| 通知 | `INotification` と `INotificationHandler<T>` または `ISyncNotificationHandler<T>` |
| 非同期ストリーム | `IStreamRequest<T>`、`IStreamHandler<TRequest,T>`、`StreamAsync` |
| 検証、計測、リソース管理 | `[Middleware]` のコールバック |
| 再試行、代替値、キャッシュ | 構造体の継続を受け取る `IMiddleware<TRequest,TResponse>` |
| 実行時に型が判明するリクエスト | 登録済みの具象型を扱う `SendObjectAsync` または `TrySendAsync` |

ハンドラーに `[Handler]` を付け、HandleAsync で ValueTask を返します。キャンセルトークンは後続の処理に渡します。ハンドラーのアセンブリを登録し、ほかのリクエスト用サービスと同じスコープで生成されたインターフェイスを解決します。

```csharp
services.AddZendiator<Orders>(c =>
{
    c.ScanHandlers<CreateOrderHandler>();
    c.AddOpenMiddleware(typeof(Validate<,>));
    c.PublishStrategy = PublishStrategy.SequentialContinueAndAggregate;
});
```

再試行では 1 回の呼び出しにつき ValueTask を一度だけ待ちます。書き込みを再試行する前に、重複実行しても結果が変わらないか確認します。例外を観測するには OnError を、代替値を返すには次段の実行を制御できるミドルウェアを使います。[ComposedApp](../samples/Zendiator.Sample.ComposedApp/) に再試行とキャッシュの例があります。

通知では購読者の実行順と失敗時の扱いを確認してください。既定では最初の失敗で中断します。ParallelWhenAll は、共有するスコープ付きサービスを並行して使える場合に選びます。基底型やインターフェイスの購読者にも通知が届きます。直接の購読者がなく、走査対象外の型は `c.AddNotification<T>()` で登録します。

キューからの再送では、受け入れるリクエスト型を明示します。[Sample.Api](../samples/Zendiator.Sample.Api/Program.cs) では Outbox の契約、JSON コンテキスト、生成された型情報の設定と Native AOT での再送を確認できます。
