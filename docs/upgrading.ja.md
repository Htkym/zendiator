# Zendiator 2.0 への移行

[English](upgrading.md) · [新規プロジェクトで使う](getting-started.ja.md)

2.0 では公開 API と生成するインターフェイスが変わります。契約、ハンドラー、アプリケーションをまとめて再ビルドしてください。パッケージはメジャーとマイナーを揃えます。パッチ番号が違っていても使えます。登録を記述するプロジェクトには `Zendiator` を追加します。

## 登録を置き換える

| 1.x | 2.0 |
| --- | --- |
| `using Zendiator.DependencyInjection` | `using Zendiator` |
| アセンブリ設定、`Handlers<T>(DispatchFamily..., typeof(...))` | `c.ScanHandlers<Marker>()` または `c.AddHandler<HandlerType>()` |
| `Pipeline<...>`、`Stage.Hook`、`Stage.Wrapper` | `c.UseMiddleware<T>()`、`[UseMiddleware<T>]`、`c.AddOpenMiddleware(typeof(Stage<,>))` |
| 空のストリーム用パイプライン | ハンドラーだけを登録 |
| フックごとのインターフェイス | `[Middleware]` と必要なコールバック |
| ラッパー | `IMiddleware<TRequest,TResponse>` または `ISyncMiddleware<TRequest,TResponse>`。次段の構造体を `IContinuation` または `ISyncContinuation` で制約 |
| 個別のセッションファクトリ | Before で状態を返し、After や Finally で受け取る。取得した破棄可能な状態はパイプラインが破棄 |

`AddZendiator` と `AddZendiator<TModule>` は同じ書き方で登録できます。マーカーが `Orders.Billing` の場合は `Orders.Generated.Billing.IZendiator` を、既定の構成では `Zendiator.IZendiator` を解決します。

`Zendiator.CodeFixes` を開発用の依存関係に追加すると、ZEN2002 から旧フックやラッパーの移行を開始できます。ソリューション全体に Fix All を適用する前に、プレビューで差分を確認してください。独自にリソースを取得・破棄する処理や複雑な制御フローは手で移行します。ZEN0035 は既存ハンドラーへの属性追加、ZEN2001 は不足しているハンドラーのひな型作成を支援します。生成後は処理の実装と登録を確認します。

## サービスの寿命を確認する

状態を持たず、安全に生成でき、破棄を必要としないクラスはインスタンスを共有できます。すべての依存関係を共有できれば、メディエーターの既定の寿命はシングルトンになります。スコープ付きサービスや呼び出しごとに生成するサービスがある場合はスコープ単位になります。独自のインスタンスやファクトリは AddZendiator より先に登録してください。

生成器は、対象ルートの型引数を当てはめたミドルウェアを、未登録の場合に限って DI に登録します。状態を持たないミドルウェアを既定の構成で使う場合、DI から取得するインスタンスは生成したパイプラインが直接呼び出すものと同じです。

コンストラクターの副作用や静的な状態によって寿命を制御したい場合は、`[Handler(Lifetime = ServiceLifetime.Transient)]` などで指定します。ミドルウェアにも同じ指定ができます。Auto はキャッシュ対象が 8 個までならフィールドに保持し、9 個以上なら最初に解決したサービスをフィールドに保持し、それ以降は必要な領域を 4 個ずつ確保します。

## 挙動を確認する

- 通知の順序は HandlerOrder、次にハンドラーの完全修飾名で決まります。Publish は同期購読者を呼び出し、PublishAsync は同期と非同期の両方を呼び出します。戦略は呼び出し時の `strategy:`、通知の属性、構成の既定値の順で選びます。最初の失敗で中断する方法、残りも実行して例外をまとめる方法、非同期処理を並行実行して完了を待つ方法があります。
- リクエストの共用体は `RequestUnion<T>()`、通知の共用体は `NotificationUnion<T>()` で登録します。各ケースの処理種別と戻り値を揃えてください。未初期化の共用体は呼び出し前に拒否します。Before が短絡時に返すエラー型は、応答の共用体にも含めます。
- `TrySendAsync(value, out var pending, token)` は未登録の型に対して false を返します。`SendObjectAsync` は ArgumentException を送出します。有効な ValueTask は一度だけ待機してください。
- ストリームは破棄までスコープを維持します。[列挙と破棄](streaming.ja.md)も参照してください。

生成した構成を確認するには `ZendiatorEmitExecutionPlan` を有効にします。[診断一覧](diagnostics/configuration.md)に出力先と設定例があります。
