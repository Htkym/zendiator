# Zendiator 2.1 の診断と実行計画

[English](configuration.md) · [登録方法](../dispatch.ja.md) · [コード修正](../../src/Zendiator.CodeFixes/README.md) · [アップグレード](../upgrading.ja.md)

`Zendiator` にはソースジェネレーターと診断機能が含まれます。エディターのコード修正を使うプロジェクトには `Zendiator.CodeFixes` を `PrivateAssets="all"` で追加します。警告をエラーとして扱う場合は、次の表の警告もビルド失敗の原因になります。

| 診断 | 重大度 | 確認すること |
| --- | --- | --- |
| [ZEN0035](ZEN0035.md) | エラー | `AddHandler<T>()` で指定するクラスに `[Handler]` を付けます。 |
| [ZEN0040～ZEN0042](../pooled-producer.md) | エラー | 明示的にプールするプロデューサーの宣言、呼び出し元、生成コードの型解決を確認します。 |
| ZEN2000 | エラー | ハンドラー、コンストラクター、コールバックの引数と型制約を確認します。モジュールの循環参照、連鎖先の未登録、同じ HTTP メソッドとパスの重複も対象です。 [入力 Union](../unions.ja.md) の型名の衝突、ケースの重複、戻り値や送信メソッドの不一致も確認します。 |
| ZEN2001 | エラー | 呼び出し先の `IZendiator` と登録したメッセージ型を照合します。ハンドラーを明示的に選ぶと、呼び出し元の自動スキャンは行われません。 |
| ZEN2002 | 警告 | [1.x の登録とミドルウェア](../upgrading.ja.md)を更新します。 |
| ZEN2003 | 情報 | [MediatR の一括修正](../migrating-from-mediatr.ja.md#roslyn-の一括修正を使う)を適用して差分を確認します。 |
| [ZEN2010](#zen2010) | エラー | バリデーションに失敗した場合の応答を返せるか確認します。 |
| ZEN2015 | 警告 | 並列配信する複数の購読者が同じ Scoped サービスを使います。逐次配信に切り替えるか、並列利用の安全性を確認してから `[ThreadSafeScoped]` を付けます。 |
| ZEN2016 | エラー | Singleton が Scoped サービスを保持しています。依存関係に合わせてライフタイムを変更します。 |
| ZEN2020 | エラー | [カーソルへの変換](../streaming.ja.md#カーソルへの変換を必須にする)が必須ですが、診断に示された構文を変換できません。 |
| ZEN2030 | 警告 | [購読ハンドル](../pubsub.ja.md)を保持して破棄します。意図的に `_ =` と書くと警告を抑制できます。 |
| ZEN2100 | 情報 | 実行計画を有効にすると、ルートごとの呼び出し順を表示します。 |

## ZEN2010

たとえば `Before` が `ValidationFailed?` を返す場合、[応答 Union](../unions.ja.md) に `ValidationFailed` を含めます。特定のルートでしかその型を返せない場合は、述語でミドルウェアの適用先を絞ります。ストリームには短絡時のエラーを返す応答 Union がありません。

## 実行計画

名前付き構成を 1 つだけ診断するには、マーカーに `[ZendiatorComposition(EmitExecutionPlan = true)]` を指定します。全構成の実行計画をファイルに出力するには、`AddZendiator` を呼ぶプロジェクトに次の設定を追加します。

```xml
<PropertyGroup>
  <ZendiatorEmitExecutionPlan>true</ZendiatorEmitExecutionPlan>
</PropertyGroup>
```

`dotnet build` の後に `obj/ZendiatorPlan.md` を開きます。`BaseIntermediateOutputPath` を変更した場合はその配下を確認します。複数のフレームワークを指定した場合、先頭以外は `obj/Release/net11.0/` など各ターゲットの中間出力先に保存されます。表と Mermaid 図で呼び出し順、HTTP ルート、応答コード、後続の配信先を確認できます。生成した C# ファイルも保存されます。

| `Optimization` 列 | 意味 |
| --- | --- |
| `sync-split` | 同期完了した場合は非同期の継続を作らずに処理を進めます。 |
| `fused-scoped` | 生成コードがスコープ内でサービスを組み立てます。 |
| `pooled-cursor` | 列挙に再利用可能なカーソルを使います。 |
| `iterator-fallback` | 元の列挙子を使う理由を併記します。 |
| `non-boxing-union` | `TryGetValue` で入力のケースを取り出します。 |
| `pubsub-bridge` | 静的な通知を動的な購読者に転送します。 |

監査では、コンストラクターの依存関係とコードから読み取れる DI 登録をたどります。任意のファクトリー内部の処理や実行時の配信戦略の変更は判定できません。実行時のライフタイムを調べる際には、先に登録したサービスも確認してください。
