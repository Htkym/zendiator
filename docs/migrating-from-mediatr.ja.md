# MediatR のリクエストを Zendiator 2.2 に移行する

[English](migrating-from-mediatr.md) · [インストール](getting-started.ja.md) · [Zendiator 1.x からの更新](upgrading.ja.md)

リクエストとハンドラーを 1 組ずつ移行します。移行中は同じホストに両方のライブラリを登録できます。型名が重なる場合は `MediatR.IRequest<T>`、`Zendiator.IRequest<T>` のように名前空間を指定します。書き込みやイベントが重複しないように、操作ごとに呼び出し先を 1 つに絞ってください。

## Roslyn の一括修正を使う

`Zendiator` と `Zendiator.CodeFixes` の 2.2.0 を追加します。後者には `PrivateAssets="all"` を指定します。MediatR を参照するプロジェクトで ZEN2003 の **Migrate MediatR to Zendiator** を選び、関連ファイルをまとめて変更する場合は **Fix All** を使います。重要度は Info です。

要求、通知、ストリーム、ハンドラー、パイプライン、送信元の呼び出しを変換します。`HandleAsync` の戻り値、`next.InvokeAsync` に渡す引数と登録順を確認してください。独自の DI 登録、型情報が失われた通知やストリーム、変数に保存した継続は個別に見直します。ビルドとテストで新しい経路を確かめてから、不要になった MediatR 参照を外します。

## クエリを移行する

`ISender.Send(query, token)` を、生成されたインターフェイスの `IZendiator.SendAsync(query, token)` に置き換えます。呼び出し側ではリクエストの具象型を使います。ハンドラーの `Task<T> Handle` は `ValueTask<T> HandleAsync` に変更し、後続の呼び出しにもキャンセルトークンを渡します。

[コンソールアプリ](getting-started.ja.md)で次のコードを実行すると `42` と表示されます。この例では移行する機能のハンドラーだけを指定しています。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(c => c.AddHandler<CalculateTotal>());
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
Console.WriteLine(await mediator.SendAsync(new LineTotal(6, 7)));

public sealed record LineTotal(int Count, int Price) : IQuery<int>;

[Handler]
public sealed class CalculateTotal : IQueryHandler<LineTotal, int>
{
    public ValueTask<int> HandleAsync(LineTotal query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new(query.Count * query.Price);
    }
}
```

複数の機能をまとめて移す場合は、`c.AddHandler<CalculateTotal>()` を `c.ScanHandlers<CalculateTotal>()` に置き換えてアセンブリ全体を対象にします。メディエーターはリクエストで使うほかのサービスと同じスコープから取得してください。

## 用途に合わせて型とメソッドを置き換える

| MediatR での呼び出しや型 | Zendiator 2.2 での対応 |
| --- | --- |
| `IRequest<T>` と `IRequestHandler<TRequest, T>` | Zendiator の同名の型か `IQuery<T>` と `IQueryHandler<TQuery, T>` を使い、ハンドラーに `[Handler]` を付ける |
| `IRequest` と `IRequestHandler<TRequest>` | 同名の型を使い、結果を返さない `ValueTask` に変更する |
| `IPublisher.Publish` | `PublishAsync` と `INotificationHandler<T>` または `ISyncNotificationHandler<T>` |
| `ISender.CreateStream` | `StreamAsync`、`IStreamRequest<T>`、`IStreamHandler<TRequest, T>` |
| `IPipelineBehavior<TRequest, TResponse>` | [各段のコールバックや後続処理を呼び出すミドルウェア](pipelines.ja.md) |
| `ISender.Send(object, token)` | 登録済みのリクエスト型に限って [`SendObjectAsync` または `TrySendAsync`](aspnetcore.ja.md) を使う |

同期計算には `ISyncRequest<T>` と `Send`、順序のある複数の応答には `IMultiRequest<T>` と `SendAllAsync` を使います。[戻り値の一覧](dispatch.ja.md)で各メソッドの型を確認できます。

## 呼び出し先を切り替える前に確認する

- 移行前後の結果、エラー、キャンセル時の動作を比較します。`ValueTask` の完了は一度だけ待ちます。呼び出しと `await` を同じ `try` ブロック内に置いてください。
- 入力の検証は `Before`、結果の変更は `After`、後処理は `Finally` で行います。`OnError` では例外を受け取ります。代替値の返却や再試行には、後続処理の呼び出しを制御するミドルウェアを使います。再試行は、同じ操作を繰り返しても書き込みなどの効果が重複しない処理に限ってください。
- [購読者の順序と失敗時の動作](pipelines.ja.md)を確認します。既定では最初の失敗で中断します。基底型とインターフェイスの購読者にも通知が届きます。並行実行する購読者は同じスコープを共有します。
- [ストリーム](streaming.ja.md)ではスコープを維持したまま途中終了とキャンセルを試します。[Outbox](aspnetcore.ja.md) を使っている場合は切り替え前に保存したデータを読み戻してテストします。

[コード修正パッケージ](../src/Zendiator.CodeFixes/README.md)が扱うのは Zendiator の診断です。MediatR の登録やパイプラインの処理は手作業で移行してください。
