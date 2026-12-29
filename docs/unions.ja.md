# Zendiator 2.2 の生成型と C# 15 の Union

[English](unions.md) · [登録と呼び出し](dispatch.ja.md) · [登録処理のサンプル](../samples/Zendiator.Sample.RequestUnions/README.md)

リクエストの Union を使うと、決められた複数の型を同じメソッドに渡せます。応答の Union にはハンドラーやミドルウェアが返す結果の型を列挙します。通知の Union では、渡されたイベントの型に応じて購読者が決まります。

## 登録内容からリクエストの Union を生成する

構成に `c.GenerateRequestUnion("OrderCommand")` を追加すると、登録したリクエストから型と送信用のオーバーロードを生成できます。.NET 10 または 11 のコンソールアプリに `Zendiator` 2.2.0 と `Microsoft.Extensions.DependencyInjection` 10.0.0 以降を追加して実行します。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(c => c.GenerateRequestUnion("OrderCommand"));
using var provider = services.BuildServiceProvider(validateScopes: true);
using var scope = provider.CreateScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

OrderCommand command = new Add(12);
Console.WriteLine(mediator.Send(in command));
command = new Remove(5);
Console.WriteLine(mediator.Send(in command));

public readonly record struct Add(int Quantity) : ISyncRequest<int>;
public readonly record struct Remove(int Quantity) : ISyncRequest<int>;

[Handler]
public sealed class Orders : ISyncRequestHandler<Add, int>, ISyncRequestHandler<Remove, int>
{
    public int Handle(Add request, CancellationToken token) => request.Quantity;
    public int Handle(Remove request, CancellationToken token) => -request.Quantity;
}
```

実行すると `12` と `-5` が表示されます。既定の構成では `Zendiator.OrderCommand` を生成します。構成を `Shop.Checkout` と名付けた場合は `Shop.Generated.Checkout.OrderCommand` になります。同期ハンドラーには `Send`、非同期ハンドラーには `SendAsync` を使います。

モジュールを展開し、ハンドラーの走査を終えた後で、対象のリクエストを決めます。ほかの要求も登録している場合は、ミドルウェアと同じ条件式で絞り込めます。たとえば注文処理の型が `IOrderCommand` を実装していれば、`c.GenerateRequestUnion("OrderCommand", r => r.IsAssignableTo<IOrderCommand>())` と書けます。`r.HasAttribute<CommandAttribute>()`、`!`、`&&`、`||` も使えます。

コンパイル時に決まる未使用の型名を指定します。対象には、互いに重ならず、呼び出すメソッドと戻り値の型が共通する公開型が 2 つ以上必要です。対象に互換性のないルートが加わった場合や、同じ名前を二度指定した場合、既存の型名と衝突した場合には [ZEN2000](diagnostics/configuration.ja.md) が出ます。

## 共有する Union を明示的に宣言する

メディエーターと別のプロジェクトで型を定義する場合は、定義側にも `Zendiator` を追加してソースジェネレーターを実行します。上の 2 つの型を使う場合、名前空間の直下にジェネリックではない公開型を宣言します。

```csharp
[InlineUnion<Add, Remove>]
public readonly partial struct SharedCommand;
```

`[InlineUnion<…>]` には、互いに重ならない公開型を 2～8 個指定できます。たとえば、3 番目のケースに `Rename` を加えると `[InlineUnion<Add, Remove, Rename>]` になります。すべてのケースに対応するハンドラーが必要です。登録した型からケースを推論する場合は `GenerateRequestUnion` を使います。

利用側で両ケースのハンドラーと `c.RequestUnion<SharedCommand>()` を登録します。同じプロジェクト内で宣言と登録を行うこともできます。

どちらの方法でも、ケースを区別するタグと型ごとのフィールドに値を格納します。`default` では `HasValue` が偽になり、送信すると例外が発生します。参照型のケースのコンストラクターは `null` を拒否します。参照型の `TryGetValue` では、成功時の出力は非 null で、失敗時は `null` になります。暗黙変換と `TryGetValue(out T)` は値型をボックス化しません。互換用の `Value` を `object` として読むとボックス化が生じる場合があります。`UnionAttribute` や `IUnion` がない環境では、ソースジェネレーターが不足分をアセンブリ内部に定義します。既存の C# 15 の Union や手書きの型も引き続き使えます。

2.1 のベンチマークで、毎回異なる値を渡して Union の作成から送信までを測ると、登録から生成した型も属性で宣言した型も、[.NET 10](benchmarks/2.1.0/report-net10.ja.md) と [.NET 11](benchmarks/2.1.0/report.ja.md) の両方で割り当ては 0 B でした。

## ハンドラーを呼ぶ前に入力を検証する

`net11.0` と C# 15 のコンソールアプリに `Zendiator` 2.2.0 と `Microsoft.Extensions.DependencyInjection` 10.0.0 を追加します。`Program.cs` を次の内容に置き換えて、入金と出金を 1 件ずつ処理します。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(c => c.RequestUnion<Change>());
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

Change[] changes = [new Credit(10), new Debit(0)];
foreach (var change in changes)
{
    var outcome = await mediator.SendAsync(change);
    Console.WriteLine(outcome switch
    {
        Accepted ok => $"Accepted {ok.Amount}",
        InvalidAmount => "Invalid amount",
        _ => throw new InvalidOperationException()
    });
}

public union Change(Credit, Debit);
public union Outcome(Accepted, InvalidAmount);
public sealed record Accepted(int Amount);
public sealed record InvalidAmount;

public sealed record Credit(int Amount) : IRequest<Outcome>
{
    [Handler]
    public static ValueTask<Outcome> HandleAsync(Credit request, CancellationToken token)
        => new(new Outcome(new Accepted(request.Amount)));
}

[UseMiddleware<CheckDebit>]
public sealed record Debit(int Amount) : IRequest<Outcome>
{
    [Handler]
    public static ValueTask<Outcome> HandleAsync(Debit request, CancellationToken token)
        => new(new Outcome(new Accepted(-request.Amount)));
}

[Middleware]
public sealed class CheckDebit
{
    private static readonly InvalidAmount Invalid = new();
    public InvalidAmount? Before(Debit request) => request.Amount <= 0 ? Invalid : null;
}
```

実行すると `Accepted 10` と `Invalid amount` が表示されます。`RequestUnion<Change>()` は入力用のメソッドを追加します。応答の `Outcome` は登録不要です。出金額が 0 のときは `CheckDebit` がエラーを返すため、出金ハンドラーは呼ばれません。

`Before` の戻り値を null 許容のエラー型にすると、`null` のときだけ処理が続きます。`UnionOutcome<InvalidAmount>` を使う場合は、処理を続けるときに `default`、止めるときにエラーを格納した値を返します。応答の Union に同じエラー型がないと [ZEN2010](diagnostics/configuration.ja.md#zen2010) が出ます。

## 入力を登録する

| 登録方法 | 各ルートの条件 | 生成されるメソッド |
| --- | --- | --- |
| リクエストに `RequestUnion<T>()` | 呼び出し方法が同じで結果の型に互換性がある | 単一ハンドラーでは `Send` または `SendAsync` |
| ストリームに `RequestUnion<T>()` | 要素の型に互換性がある | `IAsyncEnumerable<TItem>` を返す `StreamAsync` |
| 通知に `NotificationUnion<T>()` | 同じ方法で通知できる | `PublishAsync`。すべてのケースを同期的に通知できる場合は `Publish` も生成 |

入力用の Union と各ケースの型は `public` で宣言します。ケースには互いに重ならない null 非許容のクラスまたは構造体を 2 つ以上指定してください。`ref struct` は使えません。Union 自体を個別のメッセージ型と兼用することもできません。

メディエーターは選択したルートにトークンを渡し、そのルートの処理を実行します。未初期化の入力や定義にないケースは呼び出し前に `ArgumentException` で拒否します。

[ストリームのテスト](../tests/Zendiator.V2.Tests/StreamUnionTests.cs)で 2 種類の入力を確認できます。Union での通知にも[購読者の呼び出し方法](pipelines.ja.md)を指定できます。

## 値型を使うときの割り当て量を確認する

参照型のエラーを再利用すれば、入力を拒否するたびにインスタンスを生成せずに済みます。C# 15 の標準の Union で値型を格納するとボックス化が生じる場合があります。毎回値が異なる構造体は、独自の `[Union]` 型のフィールドに直接格納し、型を指定した `TryGetValue` で取り出せます。`Value` を `object` として読むとボックス化することがあります。

独自の型ではコンストラクターに渡した値と `Value` で取得する値を一致させてください。ジェネレーターは任意のコンストラクターの動作までは検証できません。[測定に使った型](../benchmarks/Zendiator.V2Benchmarks/Scenarios.cs)と[割り当て量の測定結果](benchmarks/2.0.0/report.md)を参照してください。

## 値型の要求をボックス化せずに送る

独自の Union に公開プロパティ `bool HasValue` と全ケースの `bool TryGetValue(out TCase value)` を定義します。生成コードは空の値を拒否し、`Value` を読まずに一致した型のルートへ送ります。型付きアクセサーが揃わない場合は `Value` を読みます。通常の Union を作成する時点での割り当ては別に測ってください。[実行例](../tests/Zendiator.V2.Tests/StreamUnionTests.cs)
