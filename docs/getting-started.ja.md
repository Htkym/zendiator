# リクエストを送る

[English](getting-started.md) · [実行できるサンプル](../samples/Zendiator.Sample.GettingStarted/)

通常のリクエストには .NET 10 と C# 14 以降を使います。C# の `union` を使う場合は .NET 11 と C# 15 を選んでください。

```sh
dotnet new console -n Orders -f net10.0
cd Orders
dotnet add package Zendiator --version 2.0.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

Program.cs を次の内容に置き換えます。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator();
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
Console.WriteLine(await mediator.SendAsync(new Greet(" Ada ")));

[UseMiddleware<TrimName>]
public sealed record Greet(string Name) : IRequest<string>;

[Handler]
public sealed class Greeting : IRequestHandler<Greet, string>
{
    public ValueTask<string> HandleAsync(Greet request, CancellationToken token)
        => new($"Hello, {request.Name}!");
}

[Middleware]
public sealed class TrimName
{
    public Greet Before(Greet request) => request with { Name = request.Name.Trim() };
}
```

`dotnet run` を実行すると `Hello, Ada!` と表示されます。ジェネレーターが同じアセンブリ内の Greeting を見つけ、Greet に指定した TrimName をハンドラーより先に呼び出します。

## 登録の範囲を選ぶ

既定のインターフェイスは `Zendiator.IZendiator` です。構成を分けたい場合はマーカー型を指定します。たとえば Orders 名前空間の Billing を指定すると、`Orders.Generated.Billing.IZendiator` が生成されます。複数の構成を同じファイルで使うときは、インターフェイスに別名を付けると区別できます。

```csharp
services.AddZendiator<Billing>(c =>
{
    c.ScanHandlers<Billing>();
    c.UseMiddleware<Audit>(when: static r => r.IsAssignableTo<IAudited>());
    c.AddOpenMiddleware(typeof(Timing<,>));
});
```

引数を省くと、登録を記述したアセンブリが走査対象になります。別のアセンブリは `ScanHandlers<T>()` で指定します。登録先を絞るには `AddHandler<T>()` で対象クラスを列挙します。同じ構成を複数の箇所で登録するときは、ルートとミドルウェアの指定を揃えてください。

同期処理には `ISyncRequest<T>` と `ISyncRequestHandler<TRequest,T>` を使います。リクエストと処理をまとめる場合は、リクエストを第 1 引数とする静的メソッドに `[Handler]` を付けます。残りのサービス引数は DI から解決し、キャンセルトークンは呼び出し元から引き継ぎます。[API の実装例](../samples/Zendiator.Sample.Api/Program.cs)も参照してください。

## ミドルウェアを組み合わせる

`Before` はリクエストを、`After` は応答を置き換えられます。処理時間やトランザクションを保持する場合は、`Before` で状態を返し、同じクラスの `After` や `Finally` で受け取ります。取得した状態が破棄を必要とする場合、生成コードが終了処理の後で破棄します。

```csharp
[Middleware]
public sealed class Timing<TRequest, TResponse>
{
    public long Before(in TRequest request) => System.Diagnostics.Stopwatch.GetTimestamp();

    public void Finally(in TRequest request, long started, Exception? error)
        => Console.WriteLine(System.Diagnostics.Stopwatch.GetElapsedTime(started));
}
```

非同期処理には `BeforeAsync`、`AfterAsync`、`OnErrorAsync`、`FinallyAsync` を使えます。同期コールバックは非同期ルートでも使えます。次の処理を省略したり再試行したりするときは `IMiddleware<TRequest,TResponse>` を実装します。[ComposedApp](../samples/Zendiator.Sample.ComposedApp/) では再試行、キャッシュ、複数ハンドラーの呼び出しとストリーム変換を確認できます。
