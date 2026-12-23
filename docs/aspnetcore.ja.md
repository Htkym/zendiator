# ASP.NET Core Minimal API、Outbox の再送、OpenTelemetry

[English](aspnetcore.md) · [注文 API のソース](../samples/Zendiator.Sample.Api/Program.cs) · [C# 15 の Union](unions.ja.md) · [Native AOT](release/known-limitations.md#native-aot)

## 注文 API を実行する

.NET 11 SDK を使い、リポジトリのルートから次のコマンドを実行します。既定ではチェックアウトしたソースを使ってビルドし、ローカルの HTTP サーバーで動作を確認します。

```sh
dotnet run --project samples/Zendiator.Sample.Api -c Release -- --verify
```

成功すると `PASS` と表示され、アクティビティと計測値がそれぞれ 1,004 件になります。保存した注文 1 件を再送し、3 種類の HTTP 応答を確認してから、さらに 1,000 件のリクエストを送ります。表示される時間にはクライアントの処理とローカルの通信も含まれます。

.NET 10 の Web プロジェクトを新しく作る場合は [POST の実行例](../src/Zendiator.AspNetCore/README.md)を参照してください。以下の注文 API は結果の型を定義するために C# 15 を使います。

## コマンドを HTTP POST で受け付ける

Web プロジェクトに `Zendiator` と `Zendiator.AspNetCore` の 2.0.0 を追加します。サンプルでは `CreateOrder : IRequest<OrderResult>` に `[MapPost("/api/orders")]` を付けています。静的ハンドラーは注文、DI が提供する `OrderIds`、リクエストのキャンセルトークンを受け取ります。

```csharp
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0,
        OrderJson.Default.WithAddedModifier(IOutboxJson.Configure)));
builder.Services.AddSingleton<OrderIds>();
builder.Services.AddZendiator<Commerce>(c =>
{
    c.ScanHandlers<Commerce>();
    c.AddOpenMiddleware(typeof(PositiveQuantity<,>));
    c.UseOpenTelemetry();
});
await using var app = builder.Build();
app.MapZendiatorEndpoints();
```

各パスは 1 回だけ登録します。生成されたエンドポイントは JSON の本文を読み、HTTP リクエストのスコープで `SendAsync` を呼びます。数量が 1 未満なら、注文番号を発行する前に `PositiveQuantity<,>` が入力エラーを返します。

| リクエスト本文 | Union のケース | HTTP 応答 |
| --- | --- | --- |
| `{"sku":"one","quantity":1}` | `OrderCreated` | 201 と作成結果 |
| `{"sku":"two","quantity":0}` | `ValidationFailed` | 400 と Problem Details |
| `{"sku":"blocked","quantity":1}` | `UnauthorizedError` | 403 と Problem Details |

応答が Union の場合、ケースの型名の末尾が `Created`、`ValidationFailed`、`UnauthorizedError` のときに表のステータスコードを返します。ほかの結果には 200、結果がないコマンドには 204 を返します。JSON の本文が空の場合や形式が正しくない場合は不正なリクエストとして扱います。コンテンツの種類が JSON でなければ 415 になります。認証と認可は ASP.NET Core で別途設定してください。

## Outbox のメッセージを再送する

`GenerateRequestJsonPolymorphism` は登録された具象型のリクエストを扱うための JSON メタデータを提供します。サンプルではメモリ上で JSON に変換し、読み戻しています。実際の保存、トランザクション管理、配信、再試行、重複への対処はアプリ側で実装してください。

基底となる `IOutbox` を `partial` で宣言し、`CreateOrder` に実装します。JSON のソース生成用コンテキストには基底型、すべてのコマンドの具象型、成功時の HTTP 応答の型を追加します。

```csharp
[GenerateRequestJsonPolymorphism]
public partial interface IOutbox;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(IOutbox), GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(CreateOrder))]
[JsonSerializable(typeof(OrderCreated))]
public partial class OrderJson : JsonSerializerContext;
```

基底型にはメタデータモードを指定し、冒頭の例のように `IOutboxJson.Configure` を登録します。設定済みのオプションからシリアライズに使う型情報を取得してください。例の `JsonOptions` は `Microsoft.AspNetCore.Http.Json.JsonOptions`、`IZendiator` は `Orders.Generated.Commerce` の型です。

```csharp
var options = app.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
var contract = (JsonTypeInfo<IOutbox>)options.GetTypeInfo(typeof(IOutbox));
var stored = JsonSerializer.Serialize<IOutbox>(new CreateOrder("one", 2), contract);
var message = JsonSerializer.Deserialize(stored, contract) ?? throw new InvalidDataException();
await using var scope = app.Services.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
var result = await mediator.SendObjectAsync(message);
```

生成コードは名前空間を除いた具象型の名前を識別子に使います。同じ基底型に属するコマンドの名前が同じだと、名前空間が別でも衝突します。コマンド名を変更する前に保存済みのメッセージを移行してください。

| メソッド | 動作 |
| --- | --- |
| `TrySendAsync(value, out var pending, token)` | 未登録の型には `false` を返します。成功したら `pending` の完了を一度だけ待ちます。 |
| `SendObjectAsync(value, token)` | 登録済みのリクエストを送り、未登録の型には `ArgumentException` を送出します。 |

生成コードは実行時の型が登録した型と一致する場合だけ処理を呼び出します。ボックス化できる同期リクエストも対象です。ストリーム、通知、ref 構造体は対象外です。値型を `object` として扱うとボックス化が生じるため、型が分かっている場合は[型を指定して呼び出す方法](dispatch.ja.md)を使ってください。

## トレース、メトリクス、ログを収集する

登録時に `c.UseOpenTelemetry()` を呼び、`Zendiator` のアクティビティを購読します。メーターを購読しただけでは計測は始まりません。

| 計測対象 | 名前と値 |
| --- | --- |
| アクティビティ | この注文ルートでは `Zendiator.CreateOrder` |
| メーターとヒストグラム | `Zendiator` の `zendiator.request.duration`。単位は秒、タグは `zendiator.route` |
| 構造化ログ | `ILoggerFactory` がある場合、カテゴリは `Zendiator`。Debug レベルのイベント `Dispatch` に `Route` と `ElapsedSeconds` を記録 |

[サンプル](../samples/Zendiator.Sample.Api/Program.cs)では最初のリクエストより前に `ActivityListener` と `MeterListener` を登録します。外部への出力はホスト側で設定してください。[リスナーがない場合の測定結果](benchmarks/2.0.0/report.md#telemetry)も参照できます。
