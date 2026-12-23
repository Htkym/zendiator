# ストリームの列挙

[English](streaming.md) · [実行できるサンプル](../samples/Zendiator.Sample.GettingStarted/Program.cs)

リクエストに `IStreamRequest<TItem>`、ハンドラーに `IStreamHandler<TRequest,TItem>` を実装して `[Handler]` を付けます。名前付き構成でも、ミドルウェアがなければハンドラーの登録だけで使えます。

```csharp
[Handler]
public sealed class ReadNumbersHandler : IStreamHandler<ReadNumbers, int>
{
    public async IAsyncEnumerable<int> Handle(ReadNumbers request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        for (int i = 0; i < request.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return i;
        }
    }
}

public readonly record struct ReadNumbers(int Count) : IStreamRequest<int>;
```

`StreamAsync` の戻り値は構造体です。型を保ったまま列挙するとボックス化を避けられます。

```csharp
await foreach (var item in mediator.StreamAsync(new ReadNumbers(16), requestToken)
    .WithCancellation(readerToken).ConfigureAwait(false))
{
    if (item == 3)
        break;
}
```

列挙ごとに専用のカーソルを借り、最初の読み取りで上流のリソースを取得します。列挙が終わると、生成したカーソルの型ごとに 1 個までプールに戻します。

## 所有権とキャンセル

- 列挙と破棄が終わるまで DI スコープを維持します。`await foreach` は途中で抜けたり例外が発生したりした場合も列挙子を破棄します。
- 各 MoveNextAsync の完了を一度だけ待ってから、Current の参照、次の読み取り、破棄に進みます。手動で列挙子を取得する場合は finally で DisposeAsync の完了を待ちます。列挙子をコピーしても同じカーソルを参照します。
- API に渡したトークンと列挙時のトークンはどちらも有効です。両方がキャンセル可能で異なる場合、2 個の登録を再利用できるトークンソースに接続します。列挙終了後は、列挙中に受け取ったトークンやカーソルを保持しないでください。
- 全件読み取りでも途中終了でも、先に上流を閉じ、次にミドルウェアを逆順で終了します。各段の変換処理と終了処理は、その段が次に渡したリクエストを受け取ります。After で例外が発生したときも、同じ段の OnError と Finally が動きます。Before が取得した破棄可能な状態は Finally の後に破棄します。終了処理で発生した例外が元の例外に代わって呼び出し側に届く場合があります。

## 要素を変換する

`Accept(request, item)` で要素を選別し、`Map(request, item)` で変換します。非同期版は ValueTask を返せます。各要素は内側のミドルウェアから順に処理されます。[ComposedApp](../samples/Zendiator.Sample.ComposedApp/) に実装例があります。

ジェネレーターが解析できる単純な for ループや yield は、自動的にプール済みカーソルへ変換します。別アセンブリ内の実装など、解析できない場合は元の列挙子を使うため、確保が発生する場合があります。上流のカーソルを直接制御するには `IStreamSourceHandler<TRequest,TItem,TCursor>` を使います。受け取り側を `IStreamSink<TItem>` で実装した場合は `mediator.StreamSource(request, token).ConsumeAsync(sink)` を呼び、処理を終了したいときに false を返します。

[GeneratePooledProducer](pooled-producer.md) は、条件を満たす独自の生成処理を最適化するための任意の属性です。初回実行、同時列挙、キャンセル、インターフェイスへの変換、利用者のコードや上流の処理に起因する確保は別に計測してください。
