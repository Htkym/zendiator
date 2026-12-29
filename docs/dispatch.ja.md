# Zendiator 2.2 の登録と呼び出し、DI のライフタイム

[English](dispatch.md) · [入門ガイド](getting-started.ja.md) · [ミドルウェア](pipelines.ja.md) · [ビルド時の診断](diagnostics/configuration.ja.md)

## 構成を登録する

1 つの `IZendiator` から呼べるルートとミドルウェアの組み合わせを「構成」と呼びます。登録するプロジェクトで `using Zendiator;` を指定し、`IServiceCollection` に対して `AddZendiator` を直接呼び出します。

| 登録方法 | 生成されるインターフェイス |
| --- | --- |
| `services.AddZendiator()` | `Zendiator.IZendiator` |
| `services.AddZendiator<Orders.Billing>()` | `Orders.Generated.Billing.IZendiator` |
| グローバル名前空間のマーカーを使う `services.AddZendiator<App>()` | `Generated.App.IZendiator` |

マーカー型は構成を区別するために使います。マーカー型が別のアセンブリにあっても、既定では登録を記述したアセンブリからハンドラーを探します。対象を変えるには、次のようにラムダ式で指定します。

```csharp
services.AddZendiator<Orders.Billing>(c =>
{
    c.ScanHandlers<InvoiceHandler>();
    c.AddHandler<LookupHandler<Customer>>();
    c.AddNotification<InvoicePaid>();
    c.AddOpenMiddleware(typeof(Timing<,>));
});
```

- `ScanHandlers<T>()` は `T` が属するアセンブリから、`[Handler]` が付いたアクセス可能なクラスと静的メソッドを選びます。
- `AddHandler<T>()` は属性の付いた型を 1 つ選びます。ジェネリックなハンドラーではすべての型引数を指定します。
- 走査対象と個別のハンドラーを指定すると、両方が登録されます。呼び出し元のアセンブリも対象にする場合は明示してください。
- `AddNotification<T>()` でイベントのルートを追加します。基底型やインターフェイスの購読者しかいない場合にも使えます。

ラムダ式には条件分岐を入れず、登録や代入を 1 文ずつ書きます。同じ構成を複数の場所で登録する場合は、ルートとミドルウェアの指定を揃えてください。組み合わせを変える場合はマーカー型を分けます。[複数プロジェクトのサンプル](../samples/Zendiator.Sample.Host/DependencyInjection.cs)ではアセンブリの走査と型引数を指定したハンドラーの登録を併用しています。

## メッセージに合うメソッドを選ぶ

| メッセージ | ハンドラー | メソッドと戻り値 |
| --- | --- | --- |
| `IRequest<T>` | `IRequestHandler<TRequest, T>` | `SendAsync` → `ValueTask<T>` |
| `IRequest` | `IRequestHandler<TRequest>` | `SendAsync` → `ValueTask` |
| `ISyncRequest<T>` | `ISyncRequestHandler<TRequest, T>` | `Send` → `T` |
| `ISyncRequest` | `ISyncRequestHandler<TRequest>` | `Send` → `void` |
| `IMultiRequest<T>` | 複数の `IRequestHandler<TRequest, T>` | `SendAllAsync` → `ValueTask<T[]>` |
| `ISyncMultiRequest<T>` | 複数の `ISyncRequestHandler<TRequest, T>` | `SendAll` → `T[]` または Span に書き込んだ件数 |
| `INotification` | `INotificationHandler<T>`、`ISyncNotificationHandler<T>` | [`PublishAsync`、`Publish`](pipelines.ja.md) |
| `IStreamRequest<T>` | `IStreamHandler<TRequest, T>`、`IStreamSourceHandler<TRequest, T, TCursor>` | [`StreamAsync`、`StreamSource`](streaming.ja.md) |

`IQuery<T>` と `ICommand<T>` は `IRequest<T>` を継承し、どちらも `SendAsync` で送信します。`ICommandHandler<TCommand>` の戻り値は `ValueTask<Unit>` です。結果を返さない `ValueTask` を使うには `IRequestHandler<TRequest>` を実装します。型引数を取らない `IMultiRequest` と `ISyncMultiRequest` でも結果を返さずに複数のハンドラーを呼べます。

静的メソッドに `[Handler]` を付ける場合は最初の引数にメッセージを指定します。生成コードは呼び出し元のキャンセルトークンを渡し、ほかの引数を DI から取得します。[注文 API](../samples/Zendiator.Sample.Api/Program.cs) ではこの方法で `OrderIds` を受け取ります。

通常は具象型を指定して呼び出します。.NET 10 と 11 では、`c.GenerateRequestUnion("OrderCommand")` で登録済みのリクエストをまとめた [Union を生成](unions.ja.md)できます。.NET 11 では C# 15 の Union も登録できます。デシリアライズしたオブジェクトを送る場合は[登録済みの型に限定した呼び出し](aspnetcore.ja.md)を使えます。

## 複数のハンドラーを順に呼ぶ

通常のリクエストには呼び出し方法ごとに 1 つのハンドラーを登録します。複数の結果が必要な場合は `IMultiRequest<T>` か `ISyncMultiRequest<T>` を使います。`[HandlerOrder]` の値が小さい順に実行し、既定値は 0 です。同じ値ならハンドラーの完全修飾名を序数順に比較します。

次の例は `2 quotes: 40, 60` と表示します。同期版の `SendAll` には呼び出し元で用意した `Span<T>` を渡せます。この場合はトークンも指定してください。書き込み先が短いと、ハンドラーを呼ぶ前に `ArgumentException` が発生します。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator();
using var provider = services.BuildServiceProvider(validateScopes: true);
using var scope = provider.CreateScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

Span<int> prices = stackalloc int[2];
var count = mediator.SendAll(new Quote(10), prices, CancellationToken.None);
Console.WriteLine($"{count} quotes: {prices[0]}, {prices[1]}");

public readonly record struct Quote(int Quantity) : ISyncMultiRequest<int>;

[Handler, HandlerOrder(-1)]
public sealed class Wholesale : ISyncRequestHandler<Quote, int>
{
    public int Handle(Quote request, CancellationToken token) => request.Quantity * 4;
}

[Handler]
public sealed class Retail : ISyncRequestHandler<Quote, int>
{
    public int Handle(Quote request, CancellationToken token) => request.Quantity * 6;
}
```

配列を返すメソッドは結果を格納する配列を確保します。各ハンドラーに適用されるミドルウェアは、ハンドラーごとに動作します。途中で失敗すると残りの処理は実行されません。結果が不要で、失敗後の動作を選ぶ場合は[通知](pipelines.ja.md)を使ってください。

## DI のライフタイム

独自のインスタンスやファクトリは `AddZendiator` より先に登録します。生成コードはキーのない既存の登録を維持します。`TryAdd` 系と `Add` 系のメソッドを併用する場合は、登録順と[ライフタイムの診断](diagnostics/configuration.ja.md#ライフタイムの確認)を確認してください。スコープ単位のメディエーターはスコープ内で取得し、ストリームの破棄を含むすべての操作が終わってからスコープを閉じてください。

| 対象 | 既定の動作 |
| --- | --- |
| コンパイル中のプロジェクトにある、共有条件を満たす型 | 生成コードと DI がインスタンスを共有できる |
| スコープ単位のサービス | 最初に使うときに取得し、同じスコープで再利用する |
| Transient のサービス | 呼び出しごとに取得する。DI が生成した破棄対象のインスタンスは DI が管理する |
| 静的メソッド | 呼び出し時に引数のサービスを取得する |

ジェネレーターはコンストラクター、読み取り専用フィールド、依存関係、破棄の要否、明示的なライフタイムを調べます。静的な状態やコンストラクターの副作用に依存する場合は `[Handler(Lifetime = ServiceLifetime.Transient)]` や `[Middleware(Lifetime = ServiceLifetime.Scoped)]` で指定してください。

すべてのサービスを共有できる構成では、メディエーターの既定のライフタイムはシングルトンです。それ以外ではスコープ単位になります。スコープが必要な構成でシングルトンを指定すると登録に失敗します。

`[ZendiatorComposition(ClosedServiceCache = ClosedServiceCacheMode.Auto)]` はキャッシュ対象が 8 個までならフィールドに格納します。9 個以上では最初の 1 個をフィールドに格納し、残りは必要に応じて 4 個分ずつ領域を確保します。`Inline` と `LazyBlocks` で格納方法を指定することもできます。[151 ルートでの測定結果](benchmarks/2.0.0/report.md#scale-code-generation-and-compatibility)

## 登録をモジュールにまとめる

`services.AddZendiator(c => c.AddModule<BillingRoutes>())` を呼ぶと、その位置にモジュールの登録が展開されます。登録側と同じプロジェクトにクラスを置き、公開された静的な `Configure` メソッドを 1 つ定義してください。別のモジュールも取り込めます。条件分岐、循環参照、未対応の述語は ZEN2000 で報告されます。生成するインターフェイスを分ける場合は名前付き構成を使います。

```csharp
[ZendiatorModule]
public sealed class BillingRoutes
{
    public static void Configure(ZendiatorConfiguration c)
    {
        c.AddHandler<InvoiceHandler>();
        c.UseMiddleware<Audit>(when: static r =>
            (r.IsAssignableTo<IInvoice>() || r.HasAttribute<AuditedAttribute>())
            && !r.HasAttribute<SkipAuditAttribute>());
    }
}
```

既定のインライン配置では、公開コンストラクターが 1 つで破棄処理のない Scoped クラスを生成コードから初期化できます。DI から直接解決しても同じインスタンスを使います。独自ファクトリ、Transient、破棄が必要な型の解決は DI が担当します。外部依存がある場合は初回解決を DI から始め、直接解決と同じ順序でロックを取得します。

ジェネレーターは基底型の記述を見て、無関係な型のシンボル解析を省きます。[実行計画](diagnostics/configuration.ja.md#実行計画)の `fused-scoped` は生成したスロットを表します。事前に登録したサービスには、設定済みの DI ファクトリを使用します。

## オブジェクトからの送信

`SendObjectAsync` と `TrySendAsync` は実行時の型で完全一致を調べます。対象が 16 型以下なら `switch` を使います。17 型以上なら、オブジェクトでの初回送信時に `FrozenDictionary` と 256 枠の索引を作ります。索引で型が一致しない場合は辞書で調べます。派生型は個別に登録してください。
