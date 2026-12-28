# Zendiator 2.1 でストリームを読み取る

[English](streaming.md) · [プロジェクトの作成](getting-started.ja.md) · [要素の選別と変換の例](../samples/Zendiator.Sample.GettingStarted/Program.cs)

## 先頭の 4 件を読み取る

メッセージに `IStreamRequest<TItem>`、データを返すハンドラーに `IStreamHandler<TRequest, TItem>` を実装します。[入門ガイド](getting-started.ja.md)と同じパッケージを追加し、`Program.cs` を次のコードに置き換えます。16 件のストリームから 0 ～ 3 を表示したところで列挙を終了します。

```csharp
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator();
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
using var request = new CancellationTokenSource();
using var reader = new CancellationTokenSource();

await foreach (var item in mediator.StreamAsync(new ReadNumbers(16), request.Token)
    .WithCancellation(reader.Token).ConfigureAwait(false))
{
    Console.WriteLine(item);
    if (item == 3)
        break;
}

public readonly record struct ReadNumbers(int Count) : IStreamRequest<int>;

[Handler]
public sealed class ReadNumbersHandler : IStreamHandler<ReadNumbers, int>
{
    public async IAsyncEnumerable<int> Handle(ReadNumbers request,
        [EnumeratorCancellation] CancellationToken token)
    {
        for (int i = 0; i < request.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return i;
        }
    }
}
```

具象型のリクエストを `StreamAsync` に渡すと、`PooledStream<TRequest, TItem>` という構造体が返ります。その型のまま `await foreach`、`WithCancellation`、`ConfigureAwait` を使うと、ボックス化を避けられます。[Union を受け取るメソッド](unions.ja.md)の戻り値は `IAsyncEnumerable<TItem>` です。

## キャンセルと破棄

| 操作 | 処理の内容と注意点 |
| --- | --- |
| `StreamAsync` | リクエストとトークンを保持します。参照型のリクエストに `null` を渡すと、この時点で例外が発生します。 |
| `GetAsyncEnumerator` | 列挙ごとに専用のカーソルを借ります。列挙子をコピーすると同じカーソルを参照します。 |
| 最初の `MoveNextAsync` | トークンを組み合わせ、キャンセルを確認してからデータの取得を開始します。 |
| 次の読み取り | 前の読み取りの完了を一度だけ待ちます。`MoveNextAsync` が `true` を返した場合だけ `Current` を読めます。読み取りを同時に開始すると失敗します。 |
| `DisposeAsync` | データの取得元を閉じ、開始済みのミドルウェアの終了処理を呼びます。破棄の完了まで DI スコープを維持してください。 |

リクエストと列挙のどちらのトークンでも処理をキャンセルできます。キャンセル可能なトークンが 2 つあり、両者が異なる場合は、再利用可能なトークンソースに両方を登録します。列挙中に受け取ったトークンは、列挙が終わった後まで保持しないでください。

`await foreach` は全件を読み終えた場合のほか、`break` や例外で抜けた場合にも列挙子を破棄します。手動で列挙する場合は、実行中の読み取りが完了してから `finally` で `DisposeAsync` の完了を待ちます。

## 要素を選別して変換する

`Accept(request, item)` で残す要素を選び、`Map(request, item)` で変換します。非同期の `AcceptAsync` と `MapAsync` は `ValueTask<T>` を返せます。各要素は内側のミドルウェアから順に処理されます。[GettingStarted](../samples/Zendiator.Sample.GettingStarted/Program.cs) では、1 ～ 6 のうち偶数だけを 10 倍し、40 以下の値を残すため、`20, 40` と表示されます。

取得元を閉じた後、ミドルウェアは開始時と逆の順序で終了処理を実行します。各段のコールバックが受け取るのは、その段が次に渡したリクエストです。`After` で失敗しても、その段の `OnError` と `Finally` は動きます。取得した状態は `Finally` の後に破棄されます。後処理で例外が発生すると、その例外が元の例外に代わって呼び出し元に届く場合があります。

取得元のカーソルを直接制御するには `IStreamSourceHandler<TRequest, TItem, TCursor>` を実装し、`OpenAsync` で列挙ごとに独立したカーソルを返します。

## シンクで要素を受け取る

すべての要素を 1 つのシンクで処理する場合は、`ConsumeAsync` を使えます。呼び出しごとにカーソルを管理し、コールバックの完了を待って次の要素を生成します。同期的に処理できる場合は、公開列挙子で必要な同時操作の検査を省けます。シンクが `false` を返すと正常に終了します。シンクの破棄は呼び出し元が担当します。

冒頭の例の `await foreach` ループを次のコードに置き換えます。リクエストとハンドラーの宣言は残してください。0 から 15 までの合計は 120 です。

```csharp
var total = new Total();
await mediator.StreamSource(new ReadNumbers(16), request.Token)
    .WithCancellation(reader.Token).ConsumeAsync(total);
Console.WriteLine(total.Value);

public sealed class Total : IStreamSink<int>
{
    public int Value { get; private set; }

    public ValueTask<bool> OnNextAsync(int item, CancellationToken cancellationToken)
    {
        Value += item;
        return new(true);
    }
}
```

## メモリの割り当てが発生する場合

ジェネレーターは対応するイテレーターの本体を再利用できるカーソルに変換します。単純な `yield` や末尾の `for` または `while` ループなどが対象です。属性を付ける必要はありません。変換できない場合や、別アセンブリの実装でソースを取得できない場合は元の列挙子を使います。

プールに保持する未使用のカーソルは、生成した型ごとに 1 個です。初回実行、同時列挙、キャンセル、インターフェイスへの変換、元の列挙子や利用者の処理でメモリの割り当てが発生する場合があります。[測定結果](benchmarks/2.0.0/report.md#how-to-interpret-zero-allocation)では単一スレッドとスレッドプールを分けて示しています。独自のカーソルで非公開の非同期メソッドを使う場合は [GeneratePooledProducer](pooled-producer.md) を参照してください。

実行コンテキストへの影響がないと判定でき、同じスレッドで同期完了が続くと、カーソルは要素ごとの排他制御を軽くします。初回はスレッドごとに小さな管理オブジェクトを確保する場合があります。途中で非同期処理を待つと、通常の排他制御に戻ります。最適化中に別のスレッドが処理を引き継ぐ場合、そのカーソルでは一度だけプロセス全体にメモリバリアを適用し、再利用後も通常の排他制御を続けます。次の要素の取得や破棄は、直前の操作が完了してから行ってください。

## カーソルへの変換を必須にする

`[Handler(RequirePooledStream = true)]` を指定すると、通常の列挙子が必要な場合に ZEN2020 が理由を示してビルドを止めます。実行計画では `pooled-cursor` または `iterator-fallback` と理由を確認できます。

末尾の `while` ループ、ループ内の `if (condition) yield break;`、変数 1 個の `using var` と `await using var` に対応します。フィルターと変換がすべて同期処理なら、同じループ内で要素を処理します。外部呼び出しや `AsyncLocal` へのアクセスがあり、呼び出し元への影響を除外できない場合は実行コンテキストを分離します。[テスト例](../tests/Zendiator.Stream.Tests/GeneratedStreamTests.cs)
