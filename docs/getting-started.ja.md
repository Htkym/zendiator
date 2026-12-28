# Zendiator 2.1 でリクエストを処理する

[English](getting-started.md) · [サンプル一覧](../samples/README.md) · [1.x からの更新](upgrading.ja.md)

名前を受け取ってあいさつを返すコンソールアプリを作ります。ハンドラーに名前を渡す前に、ミドルウェアで名前の前後の空白を取り除きます。.NET 10 または .NET 11 と C# 14 以降を使ってください。.NET 11 を使う場合は、次のコマンドで `-f net10.0` を `-f net11.0` に変更します。NuGet が対応するライブラリを選びます。

## プロジェクトを作る

```sh
dotnet new console -n Greetings -f net10.0
cd Greetings
dotnet add package Zendiator --version 2.1.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

`Zendiator` を追加すると、ソースジェネレーター、ランタイム、リクエストなどの型定義が使えます。最後のコマンドで DI コンテナーを追加します。ASP.NET Core には DI コンテナーが含まれています。

## ハンドラーとミドルウェアを書く

`Program.cs` を次のコードに置き換えます。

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

`Greetings` ディレクトリで `dotnet run` を実行すると、`Hello, Ada!` と表示されます。入力した名前の前後には空白が 1 つずつあります。`TrimName.Before` は空白を取り除いた名前でリクエストを作り直し、生成されたコードがそれを `Greeting.HandleAsync` に渡します。

`AddZendiator()` を呼ぶと、ジェネレーターが同じアセンブリから `[Handler]` を探し、`Zendiator.IZendiator` に `SendAsync(Greet)` を生成します。`[UseMiddleware<TrimName>]` を付けた `Greet` だけに `TrimName` が適用されます。

## モジュールで使うハンドラーを 1 つに絞る

請求モジュール専用のインターフェイスを作るには、`services.AddZendiator();` を次のコードに置き換えます。

```csharp
services.AddZendiator<Orders.Billing>(c => c.AddHandler<Greeting>());
```

`var mediator` の行で、請求モジュール用のインターフェイスを指定します。

```csharp
var mediator = scope.ServiceProvider.GetRequiredService<Orders.Generated.Billing.IZendiator>();
```

`Program.cs` の末尾に、モジュールの目印になる型を追加します。

```csharp
namespace Orders
{
    public sealed class Billing;
}
```

もう一度 `dotnet run` を実行すると、同じく `Hello, Ada!` と表示されます。請求モジュールで呼べるのは明示的に登録したハンドラーだけです。リクエストに指定した `TrimName` も引き続き動作します。

明示的に登録したクラスに `[Handler]` がない場合は [ZEN0035](diagnostics/ZEN0035.md) が出ます。呼びたいメソッドが見つからない場合は[登録内容と実行計画](diagnostics/configuration.ja.md)を確認してください。

[別のアセンブリからハンドラーを選ぶ](dispatch.ja.md) · [コールバックや再試行を追加する](pipelines.ja.md) · [ストリームを読み取る](streaming.ja.md)
