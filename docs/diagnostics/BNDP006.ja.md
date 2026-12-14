# BNDP006: ViewModel で Binder を参照しないでください

[English](BNDP006.md) | 日本語

| 項目 | 内容 |
| --- | --- |
| カテゴリ | Bindings.Practices |
| 標準重大度 | Error |
| 既定で有効 | はい |
| Code Fix | なし |

## メッセージ

> ViewModel '{0}' が Bindings.Binder を直接参照しています。メッセージの発行には IMvvmPublisher を使用し、Binder は ViewModel の外で管理してください。

## 原因

ViewModel が具象コンポーネント `Bindings.Binder` に依存しています。ViewModel は `IMvvmPublisher` を通じて再バインドを要求したり、メッセージを発行したりできます。仮想スクロール項目の `ScrollItemMvvmPublisher` のように、渡される実体が Binder 以外の場合もあります。

## 違反例

```csharp
[ViewModel]
public partial class CounterViewModel
{
    [Required] private readonly Binder _binder;
    public System.Threading.Tasks.ValueTask RefreshAsync() => _binder.RunAsync();
}
```

## 修正例

自分自身の再バインドには、生成された `PublishRebindMessage()` を使用します。独自メッセージの発行には、生成された `Publish(message)` を使用します。`Binder.Initialize()` と `Binder.RunAsync()` はバインドを設定する側で呼び出してください。

```csharp
[ViewModel]
public partial class CounterViewModel
{
    public void Refresh() => PublishRebindMessage();
}
```

## 対象範囲と例外

- `[ViewModel]` 付きの型、または `IViewModel` 実装型を検査します。継承経由の実装、partial 宣言、ネストした補助型も対象です。手書きコードと生成コードを同じ条件で検査します。
- 宣言や式で解決された型を検査します。キャスト、型判定、別名、配列、ジェネリック型引数、呼び出しやインデクサーで推論される戻り値も対象です。別の名前空間の同名型は対象外です。
- リフレクションやデータフローから実行時の型は推定しません。ViewModel が `IMvvmPublisher` としてのみ利用する場合、渡された実体が Binder でも診断しません。

## ソース生成

ソース生成は継続します。

[診断一覧](../../README_JA.md#ベストプラクティス診断) · [重大度の設定](../../README_JA.md#重大度の設定)
