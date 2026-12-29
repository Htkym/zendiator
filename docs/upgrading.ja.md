# Zendiator 2.2 に更新する

[English](upgrading.md) · [2.2.0 リリースノート](release/2.2.0-release-notes.ja.md) · [新規プロジェクト](getting-started.ja.md)

## バージョン 2.0 または 2.1 からの更新

使用中の Zendiator パッケージを 2.2.0 に揃え、生成コードを含むプロジェクトを再ビルドします。各実行時パッケージから、NuGet が `net10.0` または `net11.0` の DLL を選びます。

- 引き続き `obj/ZendiatorPlan.md` を出力するには、プロジェクトで [`ZendiatorEmitExecutionPlan`](diagnostics/configuration.ja.md#実行計画) を `true` に設定します。マーカー属性だけを指定した場合はルートの診断が有効になります。
- [HTTP ルートと認可](aspnetcore.ja.md#ルートをまとめて認可ポリシーを適用する)を確認します。ハンドラーメソッドに付けた MVC の HTTP メソッド属性も、テンプレートがあればルートを生成します。同じメソッドとパスの重複を解消し、リクエスト型やハンドラーの `[AllowAnonymous]` などの属性を確認してください。
- `TryAddScoped`、`TryAddSingleton`、`TryAddTransient` も[ライフタイムの確認](diagnostics/configuration.ja.md#ライフタイムの確認)の対象になりました。新たに診断が出た場合は、登録順と依存関係を確認します。

2.0 から更新する場合は、次の機能も利用できます。

- 実行中に購読を開始する場合は [Zendiator.PubSub](pubsub.ja.md) を追加します。メディエーターの通知を転送する場合だけ `UsePubSub()` を呼びます。
- どちらのフレームワークでも [`GenerateRequestUnion`](unions.ja.md) を使って登録済みのリクエストから型を生成できます。C# の `union` キーワードを使う場合は .NET 11 と C# 15 が必要です。
- [診断一覧](diagnostics/configuration.ja.md) で、並列ハンドラー間の Scoped サービスの共有（`ZEN2015`）、Singleton から Scoped サービスへの依存（`ZEN2016`）、購読ハンドルの破棄漏れ（`ZEN2030`）を確認してください。

以下は 1.x から移行する場合の手順です。

## バージョン 1.x の契約を移行する

Zendiator 2.0 では公開 API と生成されるインターフェイスが変わります。1.x のランタイム DLL を差し替えるだけでは移行できません。メッセージ定義、ハンドラー、ホストをまとめて再ビルドしてください。

## パッケージ参照を更新する

`Zendiator`、直接参照している `Zendiator.Abstractions`、使用中の関連パッケージを 2.2.0 に更新します。ランタイムと型定義のメジャーバージョンとマイナーバージョンを揃えてください。パッチ番号は異なっていても使えます。.NET 10 と C# 14 以降に対応しています。`union` の宣言には .NET 11 と C# 15 が必要です。

`AddZendiator` を呼ぶプロジェクトには `Zendiator` を追加します。このパッケージにはジェネレーターとインターセプターの設定が含まれます。メッセージやハンドラーを定義するだけのライブラリには `Zendiator.Abstractions` を使えます。[パッケージ一覧](../README.ja.md#nuget-パッケージ)を参照してください。

## 登録とミドルウェアを置き換える

| Zendiator 1.x | Zendiator 2.2 |
| --- | --- |
| `using Zendiator.DependencyInjection;` | `using Zendiator;` |
| `Handlers<TRequest>(DispatchFamily.SendAsync, typeof(THandler))` | `c.AddHandler<THandler>()`。ハンドラーの型から呼び出し方法が決まる |
| アセンブリの選択 | `c.ScanHandlers<TMarker>()`。呼び出し元だけを対象にする場合は指定を省略できる |
| 型引数を指定しないジェネリックハンドラーの登録 | `c.AddHandler<LookupHandler<Product>>()` のように使う型ごとに登録する |
| `Pipeline<T>` と `Stage.Hook<TStage>()` | `c.UseMiddleware<TStage>()`、`[UseMiddleware<TStage>]`、`c.AddOpenMiddleware(typeof(Stage<,>))` |
| 空のストリーム用パイプライン | ハンドラーだけを登録する |
| 入力や応答の変換、処理の監視 | `[Middleware]` と `Before`、`After`、`OnError`、`Finally` またはそれぞれの非同期版 |
| `Stage.Wrapper` やパイプラインの制御 | `IMiddleware<TRequest, TResponse>` と `IContinuation<TRequest, TResponse>` または同期版 |
| セッションファクトリ | `Before` で状態を返す。終了処理の後でパイプラインが取得済みの状態を破棄する |

次の .NET 10 コンソールアプリでは、入力を変換する名前付きの非同期ルートを 2.0 の書き方で登録します。ハンドラーが受け取る値は 21 で、`42` と表示されます。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Generated.Billing;

var services = new ServiceCollection();
services.AddZendiator<Billing>(c =>
{
    c.AddHandler<DoubleHandler>();
    c.UseMiddleware<Increment>();
});
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
Console.WriteLine(await mediator.SendAsync(new DoubleInput(20)));

public sealed class Billing;
public sealed record DoubleInput(int Value) : IRequest<int>;

[Handler]
public sealed class DoubleHandler : IRequestHandler<DoubleInput, int>
{
    public ValueTask<int> HandleAsync(DoubleInput request, CancellationToken token)
        => new(request.Value * 2);
}

[Middleware]
public sealed class Increment
{
    public DoubleInput Before(DoubleInput request) => request with { Value = request.Value + 1 };
}
```

この例の `Billing` はグローバル名前空間にあります。`Orders.Billing` を指定すると `Orders.Generated.Billing.IZendiator` が生成されます。既定の構成では `Zendiator.IZendiator` が生成されます。登録時のラムダ式は共通です。

## Roslyn のコード修正を使う

[Zendiator.CodeFixes](../src/Zendiator.CodeFixes/README.md) を `PrivateAssets="all"` で追加します。`ZEN2002` の **Migrate to Zendiator v2** で変更内容を確認してから、ソリューションに **Fix All** を適用します。変換後は意図したミドルウェアが登録されているかを確かめてください。

1.x の対応するインターフェイスや、同じリクエストとトークンをそのまま転送するストリームのラッパーは自動修正できます。セッションファクトリ、独自のカーソル管理、ストリームの入力を変更する処理は手作業で移行してください。`ZEN0035` では不足する属性を追加し、`ZEN2001` ではハンドラーを生成したり登録したりできます。生成したひな型には処理を実装してください。

## 移行後の動作を確認する

| 対象 | 確認する内容 |
| --- | --- |
| [ライフタイム](dispatch.ja.md) | 状態を持たない型は共有される場合があります。Transient は呼び出しごとに取得します。インスタンスの同一性や生成時点に依存する場合はライフタイムを明示し、独自のサービスは `AddZendiator` より先に登録します。 |
| [ミドルウェア](pipelines.ja.md) | 各段の順序、リクエストの置き換え、例外処理、成功・失敗・キャンセル時の破棄を確認します。 |
| [通知](pipelines.ja.md) | 基底型やインターフェイスの購読者、配信順、失敗時の動作を確認します。`PublishAsync` は同期の購読者も呼びます。 |
| [Union](unions.ja.md) | 入力の型が重ならず、同じ方法で処理できることを確認します。応答には検証で返すエラーをすべて含めます。未初期化の入力は引き続き呼び出し前に拒否されます。 |
| [ストリーム](streaming.ja.md) | 最初の読み取り、途中終了、キャンセルを試します。列挙子の破棄までスコープを維持します。 |
| [オブジェクトの送信](aspnetcore.ja.md) | 既知のコマンドを再送し、未登録の型を受け取った場合の動作も確認します。 |

`dotnet restore` と `dotnet build` を実行し、[生成された実行計画](diagnostics/configuration.ja.md#実行計画)を想定した登録内容と照合します。同一スコープで繰り返し呼ぶ場合と、新しいスコープで初めて呼ぶ場合の両方を試してください。
